using YALCY.Diagnostics;
using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using ReactiveUI;
using YALCY.Safety;
using YALCY.ViewModels;
using YALCY.Views.Components;

namespace YALCY.Udp;

public partial class UdpIntake : ReactiveObject
{
    public const int LEGACY_PACKET_SIZE = 47;
    public const int MIN_PACKET_SIZE = LEGACY_PACKET_SIZE;
    private const int PLAYER_STAR_POWER_COUNT_SIZE = sizeof(ushort);
    private const int PLAYER_STAR_POWER_ENTRY_SIZE = 2;
    private const int V4_FIXED_PACKET_SIZE = LEGACY_PACKET_SIZE + PLAYER_STAR_POWER_COUNT_SIZE;
    private const int FOG_DURATION_SIZE = sizeof(ushort);
    private const int CURRENT_FIXED_PACKET_SIZE = (int)ByteIndexName.PlayerStarPowerCount + PLAYER_STAR_POWER_COUNT_SIZE;
    public event Action<byte[]> PacketProcessed;
    private MainWindowViewModel? _mainViewModel;
    private readonly List<PlayerStarPowerPacketMembers> _playerStarPowerMembers = new();
    private CancellationTokenSource? _fogDurationCts;
    private readonly object _fogGate = new();
    private bool _rawFogState;
    private bool _effectiveFogState;
    private LightingSafetyController? _safetyController;
    public static int FogDurationPercent { get; set; } = 100;

    public interface IDatapacketMember
    {
        string Name { get; }
        int Index { get; }
        string ValueDescription { get; }
        object Value { get; }
        bool IsHighlighted { get; set; }
    }


    public class DatapacketMember<T> : IDatapacketMember, INotifyPropertyChanged
    {
        private T _value;
        private bool _receivedValue;
        private int _uiNotificationPending;
        private bool _isHighlighted;
        private readonly Func<T, string> _descriptionFunc;
        private readonly Action<T>? _onValueChangedAction;

        public DatapacketMember(string name, int byteNumber, Func<T, string> descriptionFunc, Action<T>? onValueChanged = null)
        {
            Name = name;
            Index = byteNumber;
            _descriptionFunc = descriptionFunc;
            _onValueChangedAction = onValueChanged;
            ValueDescription = _descriptionFunc(default(T)); // Initialize with default description
        }

        public string Name { get; set; }
        public int Index { get; set; }
        public string ValueDescription { get; private set; }

        public bool IsHighlighted
        {
            get => _isHighlighted;
            set
            {
                if (_isHighlighted != value)
                {
                    _isHighlighted = value;
                    OnPropertyChanged(nameof(IsHighlighted));
                }
            }
        }

        public T Value
        {
            get => _value;
            set
            {
                if (_receivedValue && EqualityComparer<T>.Default.Equals(_value, value)) return;
                _receivedValue = true;
                _value = value;
                ValueDescription = _descriptionFunc(value);
                _onValueChangedAction?.Invoke(value);
                NotifyValueChanged();
            }
        }

        object IDatapacketMember.Value => Value;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void NotifyValueChanged()
        {
            if (PropertyChanged == null) return;
            if (Application.Current?.ApplicationLifetime == null || Dispatcher.UIThread.CheckAccess())
            {
                OnPropertyChanged(nameof(Value));
                OnPropertyChanged(nameof(ValueDescription));
                return;
            }
            if (Interlocked.Exchange(ref _uiNotificationPending, 1) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                // Release the flag first: any subsequent update schedules the next notification.
                Interlocked.Exchange(ref _uiNotificationPending, 0);
                OnPropertyChanged(nameof(Value));
                OnPropertyChanged(nameof(ValueDescription));
            }, DispatcherPriority.Background);
        }

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    // Descriptions are pure, and one broken observer cannot prevent other observers from receiving the event.
    private static void RaisePacketEvent<T>(Action<T>? handlers, T value)
    {
        if (handlers == null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(value); }
            catch (Exception ex) { AppLog.Write(LogLevel.Error, "UDP", $"Telemetry event consumer failed: {ex.Message}"); }
        }
    }

    private sealed class PlayerStarPowerPacketMembers
    {
        public PlayerStarPowerPacketMembers(
            DatapacketMember<byte> amount,
            DatapacketMember<bool> isActive)
        {
            Amount = amount;
            IsActive = isActive;
        }

        public DatapacketMember<byte> Amount { get; }
        public DatapacketMember<bool> IsActive { get; }
    }

    public DatapacketMember<uint> Header { get; private set; } = new("Header", (byte)ByteIndexName.Header, GetHeaderByteDescription);
    public DatapacketMember<byte> DatagramVersion { get; private set; } = new("Datagram Version", (byte)ByteIndexName.DatagramVersion, GetDatagramVersionByteDescription);
    public DatapacketMember<byte> Platform { get; private set; } = new("Platform", (byte)ByteIndexName.Platform, GetPlatformByteDescription);
    public DatapacketMember<byte> CurrentScene { get; private set; } = new("Scene", (byte)ByteIndexName.CurrentScene, GetSceneIndexByteDescription);
    public DatapacketMember<byte> Paused { get; private set; } = new("Paused", (byte)ByteIndexName.PauseState, GetPauseByteDescription, value => RaisePacketEvent(OnPause, value));
    public static DatapacketMember<byte> Venue { get; private set; } = new("Venue", (byte)ByteIndexName.VenueSize, GetVenueSizeByteDescription);
    public static DatapacketMember<float> BeatsPerMinute { get; private set; } = new("Beats per minute", (byte)ByteIndexName.BeatsPerMinute, value => $"{value}");
    public DatapacketMember<byte> CurrentSongSection { get; private set; } = new("Song Section", (byte)ByteIndexName.SongSection, GetSongSectionByteDescription);
    public DatapacketMember<byte> CurrentGuitarNotes { get; private set; } = new("Guitar notes", (byte)ByteIndexName.GuitarNotes, GetInstrumentByteDescription);
    public DatapacketMember<byte> CurrentBassNotes { get; private set; } = new("Bass notes", (byte)ByteIndexName.BassNotes, GetInstrumentByteDescription);
    public DatapacketMember<byte> CurrentDrumNotes { get; private set; } = new("Drum notes", (byte)ByteIndexName.DrumsNotes, GetDrumsByteDescription, value => RaisePacketEvent(OnDrum, value));
    public DatapacketMember<byte> CurrentKeysNotes { get; private set; } = new("Keys notes", (byte)ByteIndexName.KeysNotes, GetInstrumentByteDescription);
    public DatapacketMember<float> CurrentVocalNote { get; private set; } = new("Vocal note", (byte)ByteIndexName.VocalsNote, GetVocalHarmonyByteDescription, value => RaisePacketEvent(OnVocalHarmony, value));
    public DatapacketMember<float> CurrentHarmony0Note { get; private set; } = new("Harmony 0 note", (byte)ByteIndexName.Harmony0Note, GetVocalHarmonyByteDescription, value => RaisePacketEvent(OnVocalHarmony, value));
    public DatapacketMember<float> CurrentHarmony1Note { get; private set; } = new("Harmony 1 note", (byte)ByteIndexName.Harmony1Note, GetVocalHarmonyByteDescription, value => RaisePacketEvent(OnVocalHarmony, value));
    public DatapacketMember<float> CurrentHarmony2Note { get; private set; } = new("Harmony 2 note", (byte)ByteIndexName.Harmony2Note, GetVocalHarmonyByteDescription, value => RaisePacketEvent(OnVocalHarmony, value));
    public DatapacketMember<byte> LightingCue { get; private set; } = new("Lighting cue", (byte)ByteIndexName.LightingCue, GetCueByteDescription, value => RaisePacketEvent(OnLightingCue, value));
    public DatapacketMember<byte> PostProcessing { get; private set; } = new("Post processing", (byte)ByteIndexName.PostProcessing, GetPostProcessingByteDescription, value => RaisePacketEvent(OnPostProcessing, value));
    public DatapacketMember<bool> FogState { get; private set; } = new("Fog state", (byte)ByteIndexName.FogState, GetFogStateByteDescription);
    public DatapacketMember<ushort> FogRemainingCentiseconds { get; private set; } = new("Fog remaining", (byte)ByteIndexName.FogRemainingCentiseconds, GetFogRemainingCentisecondsDescription);
    public DatapacketMember<byte> StrobeState { get; private set; } = new("Strobe state", (byte)ByteIndexName.StrobeState, GetStrobeByteDescription, value => RaisePacketEvent(OnStrobeState, value));
    public DatapacketMember<byte> Beat { get; private set; } = new("Beat", (byte)ByteIndexName.Beat, GetBeatlineByteDescription, value => RaisePacketEvent(OnBeat, value));
    public DatapacketMember<byte> Keyframe { get; private set; } = new("Keyframe", (byte)ByteIndexName.Keyframe, GetKeyFrameDescription, value => RaisePacketEvent(OnKeyFrame, value));
    public DatapacketMember<bool> BonusEffect { get; private set; } = new("Bonus effect", (byte)ByteIndexName.BonusEffect, GetBonusEffectByteDescription, value => RaisePacketEvent(OnBonusEffect, value));
    public DatapacketMember<bool> AutoGen { get; private set; } = new("AutoGen track", (byte)ByteIndexName.AutoGen, GetAutoGenByteDescription);
    public DatapacketMember<byte> Spotlight { get; private set; } = new("Spotlight", (byte)ByteIndexName.Spotlight, GetPerformerDescription, value => RaisePacketEvent(OnSpotlight, value));
    public DatapacketMember<byte> Singalong { get; private set; } = new("Singalong", (byte)ByteIndexName.Singalong, GetPerformerDescription);

    public DatapacketMember<byte> CameraCutConstraint { get; private set; } = new("Camera cut constraint",
        (byte)ByteIndexName.CameraCutConstraint, GetCameraCutConstraintDescription);

    public DatapacketMember<byte> CameraCutPriority { get; private set; } = new("Camera cut Priority",
        (byte)ByteIndexName.CameraCutPriority, GetCameraCutPriorityDescription);


    public DatapacketMember<byte> CameraCutSubject { get; private set; } = new("Camera cut subject",
        (byte)ByteIndexName.CameraCutSubject, GetCameraCutSubjectDescription);

    public DatapacketMember<ushort> PlayerStarPowerCount { get; private set; } = new("Player count",
        (byte)ByteIndexName.PlayerStarPowerCount, GetPlayerStarPowerCountDescription);


    private UdpClient? _udpClient;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private const int MaxPlayers = 64;
    private long _lastInvalidLog;
    private int _invalidSinceLastLog;
    private CancellationTokenSource? _cancellationTokenSource;
    private Task? _receiveTask;
    private Timer? _healthCheckTimer;
    private const int HEALTH_CHECK_INTERVAL_MS = 1000; // Check once per second

    internal void SetSafetyController(LightingSafetyController safetyController)
    {
        _safetyController = safetyController;
    }

    public async Task EnableUdpIntake(bool isEnabled, MainWindowViewModel? viewModel = null)
    {
        if (viewModel != null)
        {
            _mainViewModel = viewModel;
        }

        if (_mainViewModel == null)
        {
            AppLog.Write(LogLevel.Warning, "UDP", "UdpIntake: No ViewModel provided and none cached.");
            return;
        }

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!isEnabled)
            {
                await StopUdpClientAsync().ConfigureAwait(false);
                return;
            }
            if (_receiveTask is { IsCompleted: false }) return;
            await StopUdpClientAsync().ConfigureAwait(false);
            var port = _mainViewModel.UdpListenPort;
            var source = new CancellationTokenSource();
            _cancellationTokenSource = source;
            _healthCheckTimer = new Timer(HealthCheckCallback, this, HEALTH_CHECK_INTERVAL_MS, HEALTH_CHECK_INTERVAL_MS);
            StatusFooter.UpdateStatus("UDP", IntegrationStatus.Connecting);
            _receiveTask = Task.Run(() => ReceiveLoopAsync(port, source.Token));
        }
        finally { _lifecycleGate.Release(); }
    }

    private async Task ReceiveLoopAsync(int port, CancellationToken token)
    {
        var retry = 250;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = new UdpClient(AddressFamily.InterNetwork);
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.Client.ReceiveBufferSize = 65536;
                client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                _udpClient = client;
                StatusFooter.UpdateStatus("UDP", IntegrationStatus.Connecting);
                AppLog.Write(LogLevel.Information, "UDP", $"Listening on port {port}.");
                while (!token.IsCancellationRequested)
                {
                    var result = await client.ReceiveAsync(token).ConfigureAwait(false);
                    if (TryDeserializePacket(result.Buffer)) retry = 250;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) break;
                _safetyController?.NotifyStreamStopped();
                StatusFooter.UpdateStatus("UDP", IntegrationStatus.Error, $"UDP listener failed: {ex.Message}. Retrying automatically.");
                AppLog.Write(LogLevel.Warning, "UDP", $"Listener retry in {retry} ms ({ex.GetType().Name}).");
            }
            finally { _udpClient = null; }
            try { await Task.Delay(retry, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            retry = Math.Min(retry * 2, 8000);
        }
    }

    public void DeserializePacket(byte[] data)
    {
        TryDeserializePacket(data);
    }

    internal bool TryDeserializePacket(byte[] data)
    {
        var started = Stopwatch.GetTimestamp();
        if (AppLog.DebugEnabled)
            AppLog.Write(LogLevel.Debug, "UDP", $"Received {data.AsSpan().Length} bytes from YARG input.");
        if (!TryValidatePacket(data, out var validationError))
        {
            PerformanceCounters.InvalidPacket();
            _invalidSinceLastLog++;
            var now = Environment.TickCount64;
            if (_lastInvalidLog == 0 || now - _lastInvalidLog >= 5000)
            {
                AppLog.Write(LogLevel.Warning, "UDP", $"Invalid UDP packet: {validationError} ({_invalidSinceLastLog} since last report)");
                _lastInvalidLog = now;
                _invalidSinceLastLog = 0;
            }
            if (AppLog.DebugEnabled) AppLog.Write(LogLevel.Debug, "UDP", $"Bad UDP packet details: {DescribePacket(data)}");
            return false;
        }

        try
        {
            using (MemoryStream ms = new MemoryStream(data))
            using (BinaryReader reader = new BinaryReader(ms))
            {
                Header.Value = reader.ReadUInt32(); // byte count: 4
                DatagramVersion.Value = reader.ReadByte(); // 5
                UpdateVersionedMemberIndexes(DatagramVersion.Value >= (byte)DatagramVersionByte.FogRemainingDuration);
                Platform.Value = reader.ReadByte(); // 6
                CurrentScene.Value = reader.ReadByte(); // 7
                Paused.Value = reader.ReadByte(); // 8
                Venue.Value = reader.ReadByte(); // 9
                var bpm = reader.ReadSingle(); // 10-13
                BeatsPerMinute.Value = float.IsFinite(bpm) && bpm > 0 && bpm <= 1000 ? bpm : 0;
                CurrentSongSection.Value = reader.ReadByte(); // 14

                CurrentGuitarNotes.Value = reader.ReadByte(); // 15
                CurrentBassNotes.Value = reader.ReadByte(); // 16
                CurrentDrumNotes.Value = reader.ReadByte(); // 17
                CurrentKeysNotes.Value = reader.ReadByte(); // 18

                CurrentVocalNote.Value = reader.ReadSingle(); // 19-22
                CurrentHarmony0Note.Value = reader.ReadSingle(); // 23-26
                CurrentHarmony1Note.Value = reader.ReadSingle(); // 27-30
                CurrentHarmony2Note.Value = reader.ReadSingle(); // 31-34

                LightingCue.Value = reader.ReadByte(); // 35
                PostProcessing.Value = reader.ReadByte(); // 36
                var fogState = reader.ReadBoolean(); // Offset 36
                if (DatagramVersion.Value >= (byte)DatagramVersionByte.FogRemainingDuration)
                {
                    FogRemainingCentiseconds.Value = reader.ReadUInt16(); // Offsets 37-38 in v5+
                }
                else
                {
                    FogRemainingCentiseconds.Value = ushort.MaxValue;
                }
                FogState.Value = fogState;
                UpdateEffectiveFogState(fogState, FogRemainingCentiseconds.Value);
                StrobeState.Value = reader.ReadByte();
                Beat.Value = reader.ReadByte(); // 39
                Keyframe.Value = reader.ReadByte(); // 40
                BonusEffect.Value = reader.ReadBoolean(); // 41

                AutoGen.Value = reader.ReadBoolean(); // 42
                Spotlight.Value = reader.ReadByte(); // 43
                Singalong.Value = reader.ReadByte(); // 44
                CameraCutConstraint.Value = reader.ReadByte(); //45
                CameraCutPriority.Value = reader.ReadByte(); //46
                CameraCutSubject.Value = reader.ReadByte(); //47

                if (DatagramVersion.Value >= (byte)DatagramVersionByte.PlayerStarPower)
                {
                    var fixedPacketSize = DatagramVersion.Value >= (byte)DatagramVersionByte.FogRemainingDuration
                        ? CURRENT_FIXED_PACKET_SIZE
                        : V4_FIXED_PACKET_SIZE;
                    PlayerStarPowerCount.Value = reader.ReadUInt16();
                    EnsurePlayerStarPowerMemberCount(PlayerStarPowerCount.Value, fixedPacketSize);

                    for (var i = 0; i < PlayerStarPowerCount.Value; i++)
                    {
                        var playerStarPower = _playerStarPowerMembers[i];
                        playerStarPower.Amount.Value = reader.ReadByte();
                        playerStarPower.IsActive.Value = reader.ReadByte() != 0;
                    }
                }
                else
                {
                    PlayerStarPowerCount.Value = 0;
                    EnsurePlayerStarPowerMemberCount(0);
                }

            }

            _safetyController?.NotifyValidPacket();
            UdpCapture.Observe(data);
            // A broken adapter must not keep the valid-packet watchdog from being refreshed.
            if (PacketProcessed is { } handlers)
                foreach (Action<byte[]> handler in handlers.GetInvocationList())
                    try { handler(data); }
                    catch (Exception ex) { AppLog.Write(LogLevel.Error, "UDP", $"Packet consumer failed: {ex.Message}"); }
            PerformanceCounters.ValidPacket(Stopwatch.GetTimestamp() - started);
            return true;
        }
        catch (Exception ex)
        {
            PerformanceCounters.InvalidPacket();
            AppLog.Write(LogLevel.Error, "UDP", $"Error reading UDP data: {ex.Message}");
            AppLog.Write(LogLevel.Debug, "UDP", $"Bad UDP packet details: {DescribePacket(data)}");
            return false;
        }
    }

    internal static bool TryValidatePacket(ReadOnlySpan<byte> data, out string validationError)
    {
        if (data.Length < sizeof(uint) + sizeof(byte))
        {
            validationError = $"packet is too short ({data.Length} bytes)";
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != PACKET_HEADER)
        {
            validationError = "packet header is not YARG";
            return false;
        }

        var version = data[(int)ByteIndexName.DatagramVersion];
        if (version < (byte)DatagramVersionByte.CameraCut || version > (byte)DatagramVersionByte.FogRemainingDuration)
        {
            validationError = $"unsupported YARG datagram version {version}";
            return false;
        }
        var fixedPacketSize = version switch
        {
            >= (byte)DatagramVersionByte.FogRemainingDuration => CURRENT_FIXED_PACKET_SIZE,
            >= (byte)DatagramVersionByte.PlayerStarPower => V4_FIXED_PACKET_SIZE,
            _ => LEGACY_PACKET_SIZE
        };

        if (data.Length < fixedPacketSize)
        {
            validationError = $"packet is incomplete ({data.Length} bytes, expected at least {fixedPacketSize})";
            return false;
        }

        var expectedPacketSize = fixedPacketSize;
        if (version >= (byte)DatagramVersionByte.PlayerStarPower)
        {
            var playerCountOffset = fixedPacketSize - PLAYER_STAR_POWER_COUNT_SIZE;
            var playerCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(playerCountOffset, PLAYER_STAR_POWER_COUNT_SIZE));
            if (playerCount > MaxPlayers)
            {
                validationError = $"player count {playerCount} exceeds limit {MaxPlayers}";
                return false;
            }
            expectedPacketSize = GetExpectedPacketSize(playerCount, fixedPacketSize);
        }

        if (data.Length != expectedPacketSize)
        {
            validationError = $"packet size is {data.Length} bytes; expected exactly {expectedPacketSize}";
            return false;
        }

        validationError = string.Empty;
        return true;
    }

    private static string DescribePacket(byte[] data)
    {
        var header = data.Length >= sizeof(uint)
            ? $"0x{BitConverter.ToUInt32(data, 0):X8}"
            : "n/a";
        var datagramVersion = data.Length > (int)ByteIndexName.DatagramVersion
            ? data[(int)ByteIndexName.DatagramVersion].ToString()
            : "n/a";
        var playerStarPowerCount = data.Length >= CURRENT_FIXED_PACKET_SIZE
            ? BitConverter.ToUInt16(data, (int)ByteIndexName.PlayerStarPowerCount).ToString()
            : "n/a";
        var previewLength = Math.Min(data.Length, 16);
        var preview = previewLength > 0
            ? BitConverter.ToString(data, 0, previewLength)
            : "<empty>";

        return $"length={data.Length}, minAccepted={MIN_PACKET_SIZE}, fixedParserBytes={CURRENT_FIXED_PACKET_SIZE}, header={header}, expectedHeader=0x{PACKET_HEADER:X8}, datagramVersion={datagramVersion}, playerStarPowerCount={playerStarPowerCount}, preview={preview}";
    }

    private static int GetExpectedPacketSize(ushort playerStarPowerCount, int fixedPacketSize)
    {
        return fixedPacketSize + (playerStarPowerCount * PLAYER_STAR_POWER_ENTRY_SIZE);
    }

    private void UpdateVersionedMemberIndexes(bool hasFogDuration)
    {
        var offset = hasFogDuration ? 0 : -FOG_DURATION_SIZE;
        StrobeState.Index = (int)ByteIndexName.StrobeState + offset;
        Beat.Index = (int)ByteIndexName.Beat + offset;
        Keyframe.Index = (int)ByteIndexName.Keyframe + offset;
        BonusEffect.Index = (int)ByteIndexName.BonusEffect + offset;
        AutoGen.Index = (int)ByteIndexName.AutoGen + offset;
        Spotlight.Index = (int)ByteIndexName.Spotlight + offset;
        Singalong.Index = (int)ByteIndexName.Singalong + offset;
        CameraCutConstraint.Index = (int)ByteIndexName.CameraCutConstraint + offset;
        CameraCutPriority.Index = (int)ByteIndexName.CameraCutPriority + offset;
        CameraCutSubject.Index = (int)ByteIndexName.CameraCutSubject + offset;
        PlayerStarPowerCount.Index = (int)ByteIndexName.PlayerStarPowerCount + offset;
    }

    private void EnsurePlayerStarPowerMemberCount(ushort playerStarPowerCount, int fixedPacketSize = V4_FIXED_PACKET_SIZE)
    {
        for (var i = 0; i < _playerStarPowerMembers.Count; i++)
        {
            var packetIndex = fixedPacketSize + (i * PLAYER_STAR_POWER_ENTRY_SIZE);
            _playerStarPowerMembers[i].Amount.Index = packetIndex;
            _playerStarPowerMembers[i].IsActive.Index = packetIndex + 1;
        }

        while (_playerStarPowerMembers.Count < playerStarPowerCount)
        {
            var playerIndex = _playerStarPowerMembers.Count;
            var packetIndex = fixedPacketSize + (playerIndex * PLAYER_STAR_POWER_ENTRY_SIZE);
            var playerNumber = playerIndex + 1;
            var members = new PlayerStarPowerPacketMembers(
                new DatapacketMember<byte>($"Player {playerNumber} star power", packetIndex, GetPlayerStarPowerAmountDescription),
                new DatapacketMember<bool>($"Player {playerNumber} star power active", packetIndex + 1, GetPlayerStarPowerActiveDescription));

            _playerStarPowerMembers.Add(members);
            AddPlayerStarPowerMemberToView(members.Amount);
            AddPlayerStarPowerMemberToView(members.IsActive);
        }

        while (_playerStarPowerMembers.Count > playerStarPowerCount)
        {
            var memberIndex = _playerStarPowerMembers.Count - 1;
            var members = _playerStarPowerMembers[memberIndex];
            _playerStarPowerMembers.RemoveAt(memberIndex);
            RemovePlayerStarPowerMemberFromView(members.Amount);
            RemovePlayerStarPowerMemberFromView(members.IsActive);
        }
    }

    private void AddPlayerStarPowerMemberToView(IDatapacketMember member)
    {
        if (_mainViewModel == null)
        {
            return;
        }

        void Add()
        {
            if (!_mainViewModel.CombinedCollection.Contains(member))
            {
                _mainViewModel.CombinedCollection.Add(member);
                _mainViewModel.RegisterMemberForReordering(member);
            }
        }

        if (Application.Current?.ApplicationLifetime == null)
        {
            Add();
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Add();
        }
        else
        {
            Dispatcher.UIThread.Post(Add);
        }
    }

    private void UpdateEffectiveFogState(bool fogState, ushort remainingCentiseconds)
    {
        lock (_fogGate)
        {
            if (!fogState)
            {
                _rawFogState = false;
                CancelFogTimerLocked();
                SetEffectiveFogState(false);
                return;
            }
            // Zero is an immediate off, even if the setting is changed mid-cue.
            if (FogDurationPercent == 0 || remainingCentiseconds == 0)
            {
                _rawFogState = true;
                CancelFogTimerLocked();
                SetEffectiveFogState(false);
                return;
            }
            if (_rawFogState) return;
            _rawFogState = true;
            SetEffectiveFogState(true);
            if (remainingCentiseconds == ushort.MaxValue) return;
            CancelFogTimerLocked();
            _fogDurationCts = new CancellationTokenSource();
            var source = _fogDurationCts;
            var duration = TimeSpan.FromMilliseconds(remainingCentiseconds * 10.0 * Math.Clamp(FogDurationPercent, 0, 100) / 100.0);
            _ = TurnFogOffAfterAsync(duration, source, source.Token);
        }
    }

    private void CancelFogTimerLocked()
    {
        _fogDurationCts?.Cancel();
        _fogDurationCts?.Dispose();
        _fogDurationCts = null;
    }

    private async Task TurnFogOffAfterAsync(TimeSpan duration, CancellationTokenSource source, CancellationToken token)
    {
        try
        {
            await Task.Delay(duration, token).ConfigureAwait(false);
            lock (_fogGate)
            {
                if (ReferenceEquals(_fogDurationCts, source) && !token.IsCancellationRequested && _rawFogState)
                {
                    SetEffectiveFogState(false);
                    CancelFogTimerLocked();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void SetEffectiveFogState(bool value)
    {
        if (_effectiveFogState == value)
        {
            return;
        }

        _effectiveFogState = value;
        RaisePacketEvent(OnFogState, value);
    }

    internal void EnterSafetyBlackout()
    {
        lock (_fogGate)
        {
            CancelFogTimerLocked();
            _rawFogState = false;
            _effectiveFogState = false;
        }
    }

    internal void ReplayOutputState()
    {
        RaisePacketEvent(OnLightingCue, LightingCue.Value);
        RaisePacketEvent(OnStrobeState, StrobeState.Value);
        lock (_fogGate) RaisePacketEvent(OnFogState, _effectiveFogState);
    }

    private void RemovePlayerStarPowerMemberFromView(IDatapacketMember member)
    {
        if (_mainViewModel == null)
        {
            return;
        }

        void Remove()
        {
            _mainViewModel.CombinedCollection.Remove(member);
            _mainViewModel.UnregisterMemberForReordering(member);
        }

        if (Application.Current?.ApplicationLifetime == null)
        {
            Remove();
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Remove();
        }
        else
        {
            Dispatcher.UIThread.Post(Remove);
        }
    }

    private static void HealthCheckCallback(object? state)
    {
        try
        {
            if (state is UdpIntake intake && intake._cancellationTokenSource is { IsCancellationRequested: false })
            {
                intake._safetyController?.CheckForTimeout();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write(LogLevel.Error, "UDP", $"Error in UDP health check: {ex.Message}");
        }
    }

    private async Task StopUdpClientAsync()
    {
        var cancellation = _cancellationTokenSource;
        var receiver = _receiveTask;
        cancellation?.Cancel();
        var timer = _healthCheckTimer;
        _healthCheckTimer = null;
        if (timer != null) await timer.DisposeAsync().ConfigureAwait(false);
        if (receiver != null)
        {
            try { await receiver.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _safetyController?.NotifyStreamStopped();
        cancellation?.Dispose();
        _cancellationTokenSource = null;
        _receiveTask = null;
        _udpClient = null;
        StatusFooter.UpdateStatus("UDP", IntegrationStatus.Off);
    }
}
