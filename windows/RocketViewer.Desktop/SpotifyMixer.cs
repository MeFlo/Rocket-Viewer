using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace RocketViewer;

internal static class SpotifyMixer
{
    // Enumerate render endpoints because Spotify can use a device other than the
    // one selected for the game. Never fall back to the endpoint master volume.
    internal static int? ReadOrSet(int? percent = null)
    {
        int? current = null;
        using var devices = new MMDeviceEnumerator();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        using (device)
        {
            try
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; ++i)
                {
                    using var session = sessions[i];
                    if (session.State == AudioSessionState.AudioSessionStateExpired || session.GetProcessID == 0) continue;
                    using var process = Process.GetProcessById((int)session.GetProcessID);
                    if (!process.ProcessName.Equals("Spotify", StringComparison.OrdinalIgnoreCase)) continue;
                    var mixer = session.SimpleAudioVolume;
                    if (mixer == null) continue;
                    if (percent is int volume) mixer.Volume = Math.Clamp(volume, 0, 100) / 100f;
                    if (current == null || session.State == AudioSessionState.AudioSessionStateActive)
                        current = (int)Math.Round(mixer.Volume * 100);
                }
            }
            // An output or process can disappear between enumeration and lookup.
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception) { }
        }
        return current;
    }
}
