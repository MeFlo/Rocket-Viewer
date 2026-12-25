using System.Windows;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace RocketViewer;

public partial class MainWindow
{
    private PixooDisplay? _pixoo;

    private int ReadPixooLevel() => int.TryParse(PixooLevel.Text, out int level) && level is >= 1 and <= 100
        ? level : EnablePixoo.IsChecked == true ? 0 : 60;

    private void ConfigurePixoo()
    {
        _pixoo?.Dispose();
        PixooStatus.Text = "";
        _pixoo = _settings.PixooEnabled
            ? new PixooDisplay(_settings, message => PixooStatus.Text = message) : null;
    }

    private void TestPixoo(object sender, RoutedEventArgs e)
    {
        if (_pixoo == null || _settings.PixooName != PixooDevice.Text.Trim() ||
            _settings.PixooBrightness != ReadPixooLevel())
            PixooStatus.Text = "Bitte zuerst speichern.";
        else _pixoo.Test();
    }
}

internal sealed class PixooDisplay : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim changed = new(0, 1);
    private PixooScore? latest;
    private string? match;
    private bool testing;

    internal PixooDisplay(Settings settings, Action<string> status) =>
        _ = Run(settings, status, stop.Token);

    internal void Show(string? matchId, int blue, int orange, bool final)
    {
        var next = new PixooScore(blue, orange, final);
        if (latest == next && match == matchId) return;
        match = matchId;
        latest = next;
        Signal();
    }

    internal void Finish()
    {
        if (latest is { } score) Show(match, score.Blue, score.Orange, true);
    }

    internal void Test()
    {
        testing = true;
        Signal();
    }

    // All changes and continuations run on the window dispatcher.
    private void Signal()
    {
        if (changed.CurrentCount == 0) changed.Release();
    }

    private async Task Run(Settings settings, Action<string> status, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                status("Suche gekoppelten Pixoo …");
                var devices = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelector()).AsTask(token);
                var matches = devices.Where(d => string.IsNullOrWhiteSpace(settings.PixooName)
                    ? d.Name.Contains("Pixoo", StringComparison.OrdinalIgnoreCase)
                    : d.Name.Equals(settings.PixooName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1)
                {
                    status(matches.Length == 0 ? "Kein Pixoo gefunden. Kopplung prüfen." : "Bitte eindeutigen Bluetooth-Namen angeben.");
                    await changed.WaitAsync(TimeSpan.FromSeconds(15), token);
                    continue;
                }
                using var device = await BluetoothDevice.FromIdAsync(matches[0].Id).AsTask(token);
                if (device == null) throw new IOException();
                var result = await device.GetRfcommServicesForIdAsync(RfcommServiceId.SerialPort).AsTask(token);
                using var service = result.Services.FirstOrDefault() ?? throw new IOException();
                using var socket = new StreamSocket();
                await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName).AsTask(token);
                using var writer = new DataWriter(socket.OutputStream);
                async Task Send(byte[] packet)
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteBytes(packet);
                    if (await writer.StoreAsync().AsTask(token) != packet.Length) throw new IOException();
                }
                await Send(PixooScore.Brightness(settings.PixooBrightness));
                status("Verbunden mit " + device.Name);
                PixooScore? sent = null;
                string? sentMatch = null;
                bool redraw = false;
                while (true)
                {
                    if (testing)
                    {
                        sent = null;
                        testing = false;
                        var demo = new PixooScore(3, 2, false);
                        foreach (var frame in demo.AnimationFrom(new PixooScore(2, 2, false))
                            .Concat((demo with { Final = true }).AnimationFrom(demo)))
                        {
                            await Send(frame);
                            await Task.Delay(120, token);
                        }
                        await Send(demo.Frame());
                        await Task.Delay(600, token);
                    }
                    if (latest is { } score && (redraw || sent != score || sentMatch != match))
                    {
                        var currentMatch = match;
                        if (LiveMatchState.SameMatch(sentMatch, currentMatch))
                        {
                            foreach (var frame in score.AnimationFrom(sent))
                            {
                                if (latest != score || currentMatch != match) break;
                                await Send(frame);
                                await Task.Delay(score.Final ? 160 : 110, token);
                            }
                        }
                        if (latest != score || currentMatch != match)
                        {
                            redraw = true;
                            continue;
                        }
                        await Send(score.Frame());
                        sent = score;
                        sentMatch = currentMatch;
                        redraw = false;
                    }
                    await changed.WaitAsync(token);
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                status("Verbindung fehlgeschlagen. Prüfe Bluetooth und Handy-App.");
                try { await Task.Delay(10000, token); }
                catch (OperationCanceledException) { return; }
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
        }
    }

    public void Dispose() => stop.Cancel();
}
