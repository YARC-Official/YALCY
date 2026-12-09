using ReactiveUI;
using YALCY.Integrations;

namespace YALCY.ViewModels;

public partial class MainWindowViewModel
{
    public int NetworkDmxFps
    {
        get => OutputRefreshRates.NetworkDmx;
        set { OutputRefreshRates.NetworkDmx = value; this.RaisePropertyChanged(nameof(NetworkDmxFps)); }
    }
    public int SerialDmxFps
    {
        get => OutputRefreshRates.SerialDmx;
        set { OutputRefreshRates.SerialDmx = value; this.RaisePropertyChanged(nameof(SerialDmxFps)); }
    }
    public int HueFps
    {
        get => OutputRefreshRates.Hue;
        set { OutputRefreshRates.Hue = value; this.RaisePropertyChanged(nameof(HueFps)); }
    }
    public int OpenRgbFps
    {
        get => OutputRefreshRates.OpenRgb;
        set { OutputRefreshRates.OpenRgb = value; this.RaisePropertyChanged(nameof(OpenRgbFps)); }
    }
}
