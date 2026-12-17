using NAudio.CoreAudioApi;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Synaesthesia
{
    // An app's volume in the Windows volume mixer, found from the app ID that Windows' media
    // session reports (GlobalSystemMediaTransportControlsSession.SourceAppUserModelId). Works on
    // the default output device only. The level is relative to the system volume, like the mixer's.
    internal static class AppVolume
    {
        // The app's volume from 0 to 1, or null if it has no audio session on the default device.
        public static float? GetVolume(string appId)
        {
            float? volume = null;
            ForEachSession(appId, session =>
            {
                volume = session.SimpleAudioVolume.Volume;
                return false;
            });
            return volume;
        }

        // Sets every one of the app's audio sessions on the default device. Returns false if it has none.
        public static bool SetVolume(string appId, float volume)
        {
            bool found = false;
            ForEachSession(appId, session =>
            {
                session.SimpleAudioVolume.Volume = Math.Clamp(volume, 0f, 1f);
                found = true;
                return true;
            });
            return found;
        }

        // Calls action for each audio session belonging to appId, until it returns false.
        private static void ForEachSession(string appId, Func<AudioSessionControl, bool> action)
        {
            if (string.IsNullOrEmpty(appId))
            {
                return;
            }

            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = device.AudioSessionManager.Sessions;
                var matches = new Dictionary<uint, bool>();     // process ID -> whether it belongs to appId

                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    if (session.IsSystemSoundsSession)
                    {
                        continue;
                    }

                    uint processId = session.GetProcessID;
                    if (!matches.TryGetValue(processId, out bool isApp))
                    {
                        isApp = ProcessBelongsTo(processId, appId);
                        matches[processId] = isApp;
                    }

                    if (isApp && !action(session))
                    {
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine($"AppVolume: couldn't reach the audio sessions: {e.Message}");
            }
        }

        // A packaged app's process carries the same app ID as its media session (e.g.
        // "Microsoft.ZuneMusic_...!Microsoft.ZuneMusic" for Media Player). A desktop app's media session
        // is named after the app instead: its exe ("vlc.exe") or a name the app chose ("MSEdge" for msedge.exe).
        private static bool ProcessBelongsTo(uint processId, string appId)
        {
            var packagedId = GetPackagedAppId(processId);
            if (packagedId != null)
            {
                return string.Equals(packagedId, appId, StringComparison.OrdinalIgnoreCase);
            }

            string processName;
            try
            {
                processName = Process.GetProcessById((int)processId).ProcessName;
            }
            catch (Exception)
            {
                return false;   // the process has exited
            }

            var appName = Path.GetFileNameWithoutExtension(appId);
            return string.Equals(processName, appName, StringComparison.OrdinalIgnoreCase);
        }

        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int ErrorSuccess = 0;
        private const int ErrorInsufficientBuffer = 122;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder appId);

        // The app ID of a packaged app's process, or null for a desktop app (or a process we can't open).
        private static string GetPackagedAppId(uint processId)
        {
            var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (process == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                uint length = 0;
                if (GetApplicationUserModelId(process, ref length, null) != ErrorInsufficientBuffer)
                {
                    return null;    // not packaged
                }

                var appId = new StringBuilder((int)length);
                return GetApplicationUserModelId(process, ref length, appId) == ErrorSuccess ? appId.ToString() : null;
            }
            finally
            {
                CloseHandle(process);
            }
        }
    }
}
