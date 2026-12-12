using SerialWorkBench.Hardware.Discovery;
using Wpf.Ui.Controls;

namespace SerialWorkBench.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();

        var ports = new WindowsSerialPortEnumerator().EnumeratePorts();
        StatusText.Text = $"Detected {ports.Count} COM port(s) via SetupAPI/CfgMgr32.";
    }
}
