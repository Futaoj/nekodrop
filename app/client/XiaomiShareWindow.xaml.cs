// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using QRCoder;

namespace NekoDrop;

/// <summary>Shows the Xiaomi Share pairing QR code and optional Wi-Fi credentials.</summary>
public partial class XiaomiShareWindow : Window
{
    readonly XiaomiShareEngine _engine;
    bool _ready;

    public XiaomiShareWindow(XiaomiShareEngine engine)
    {
        InitializeComponent();
        _engine = engine;
        var hint = XiaomiShareEngine.ReadNetworkHint();
        SsidBox.Text = hint.Ssid;
        NetworkKeyBox.Text = hint.NetworkKey;
        Loaded += (_, _) =>
        {
            _ready = true;
            RenderQr();
        };
    }

    void RenderQr()
    {
        if (!_ready) return;
        try
        {
            var payload = _engine.PairingPayload(SsidBox.Text.Trim(), NetworkKeyBox.Text);
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            using (var stream = new MemoryStream(png))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();
            QrImage.Source = image;
            var pairing = _engine.Pairing!;
            EndpointText.Text = L.F("mx.endpoint", pairing.Address, pairing.Port);
            StatusText.Text = SsidBox.Text.Trim().Length == 0
                ? L.T("mx.fillSsid")
                : L.T("mx.qrReady");
        }
        catch (Exception e)
        {
            QrImage.Source = null;
            EndpointText.Text = L.T("mx.err.notReady");
            StatusText.Text = e is InvalidOperationException or ArgumentException
                ? L.T("mx.err.notReady")
                : L.T("mx.err.qr");
            App.EngineLog("xiaomi: QR: " + e.GetType().Name + ": " + e.Message);
        }
    }

    void Pairing_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => RenderQr();

    void NetworkKey_Changed(object sender, RoutedEventArgs e) => RenderQr();

    void Refresh_Click(object sender, RoutedEventArgs e) => RenderQr();

    void HeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
