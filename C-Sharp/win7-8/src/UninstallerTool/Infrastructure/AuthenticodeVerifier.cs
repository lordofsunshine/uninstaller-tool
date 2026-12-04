using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UninstallerTool.Core;

namespace UninstallerTool.Infrastructure
{
    internal static class AuthenticodeVerifier
    {
        private const uint UiChoiceNone = 2;
        private const uint ChoiceFile = 1;
        private const uint StateActionVerify = 1;
        private const uint StateActionClose = 2;
        private const uint CacheOnlyUrlRetrieval = 0x1000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint Size;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string FilePath;
            public IntPtr FileHandle;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustData
        {
            public uint Size;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr FileInfo;
            public uint StateAction;
            public IntPtr StateData;
            public string UrlReference;
            public uint ProviderFlags;
            public uint UiContext;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref WinTrustData data);

        public static bool IsTrusted(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return false;
            }

            IntPtr fileInfoPointer = IntPtr.Zero;
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf(typeof(WinTrustData)),
                UiChoice = UiChoiceNone,
                RevocationChecks = 0,
                UnionChoice = ChoiceFile,
                StateAction = StateActionVerify,
                ProviderFlags = CacheOnlyUrlRetrieval
            };

            try
            {
                var fileInfo = new WinTrustFileInfo
                {
                    Size = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo)),
                    FilePath = Path.GetFullPath(path)
                };
                fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
                Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);
                data.FileInfo = fileInfoPointer;
                var status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                return status == 0;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (System.Security.SecurityException)
            {
                return false;
            }
            finally
            {
                if (data.StateData != IntPtr.Zero)
                {
                    data.StateAction = StateActionClose;
                    try
                    {
                        WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                    }
                    catch (DllNotFoundException)
                    {
                    }
                    catch (EntryPointNotFoundException)
                    {
                    }
                }

                if (fileInfoPointer != IntPtr.Zero)
                {
                    Marshal.DestroyStructure(fileInfoPointer, typeof(WinTrustFileInfo));
                    Marshal.FreeHGlobal(fileInfoPointer);
                }
            }
        }

        public static bool IsInUserWritableLocation(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var publicDirectory = string.IsNullOrWhiteSpace(profile)
                ? string.Empty
                : Path.Combine(Path.GetDirectoryName(profile) ?? string.Empty, "Public");
            var roots = new[]
            {
                Safety.LocalAppDataDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.GetTempPath(),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                publicDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            }.Where(item => !string.IsNullOrWhiteSpace(item));

            return roots.Any(root => Safety.IsWithin(path, root));
        }
    }
}
