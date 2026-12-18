using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using SA = global::SteamAudio;

namespace Bun3.Unity.Audio.SteamAudio
{
    /// <summary>
    /// Whether the Steam Audio native library runs on this machine. Probed once on first use, main thread only.
    /// When it does not, planar outputs play with straight-line distance attenuation and no walls.
    /// </summary>
    public static class SteamAudioAvailability
    {
        private static int _state;
        private static Exception _error;

        /// <summary>True when phonon loads and creates a context.</summary>
        public static bool IsAvailable
        {
            get
            {
                if (_state == 0)
                {
                    Probe();
                }

                return _state == 1;
            }
        }

        /// <summary>The probe failure, or null when available.</summary>
        public static Exception Error
        {
            get
            {
                if (_state == 0)
                {
                    Probe();
                }

                return _error;
            }
        }

        private static void Probe()
        {
            try
            {
                var settings = new SA.ContextSettings
                {
                    version = SA.Constants.kVersion,
                    simdLevel = SA.SIMDLevel.AVX2,
                };
                var status = SA.API.iplContextCreate(ref settings, out var context);
                if (status != SA.Error.Success)
                {
                    throw new InvalidOperationException($"iplContextCreate returned {status}.");
                }

                SA.API.iplContextRelease(ref context);
                _state = 1;
            }
            catch (Exception error)
            {
                _error = error;
                _state = 2;
                Debug.LogError(
                    "Bun3.Unity.Audio.SteamAudio: Steam Audio is unavailable on this machine; positional sound plays without "
                        + $"native spatial rendering. {error.GetType().Name}: {error.Message} {DescribeLibrary()}"
                );
            }
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private const int ProcessorFeatureAvx = 39;

        // Reports why Windows refuses the shipped library, e.g. 126 missing, 225 virus or PUA block, 4551 application control policy.
        private static string DescribeLibrary()
        {
            string path = Path.Combine(Application.dataPath, "Plugins", "x86_64", "phonon.dll");
            var file = new FileInfo(path);
            string library = file.Exists ? $"phonon.dll present ({file.Length} bytes)" : "phonon.dll missing";
            var module = LoadLibraryExW(path, IntPtr.Zero, 0);
            int win32 = module == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            if (module != IntPtr.Zero)
            {
                FreeLibrary(module);
            }

            return $"[{library}, LoadLibrary Win32 error {win32}, AVX {(IsProcessorFeaturePresent(ProcessorFeatureAvx) ? "yes" : "no")}]";
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32.dll")]
        private static extern bool IsProcessorFeaturePresent(int feature);
#else
        private static string DescribeLibrary() => string.Empty;
#endif
    }
}
