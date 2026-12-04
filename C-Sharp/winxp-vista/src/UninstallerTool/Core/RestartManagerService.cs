using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal static class RestartManagerService
    {
        private const int ErrorMoreData = 234;
        private const int ErrorSuccess = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct RmUniqueProcess
        {
            public int ProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string ApplicationName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string ServiceName;
            public int ApplicationType;
            public uint ApplicationStatus;
            public uint SessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint sessionHandle, int flags, StringBuilder sessionKey);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(
            uint sessionHandle,
            uint fileCount,
            string[] fileNames,
            uint applicationCount,
            IntPtr applications,
            uint serviceCount,
            string[] serviceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(
            uint sessionHandle,
            out uint processInfoNeeded,
            ref uint processInfoCount,
            IntPtr affectedApplications,
            ref uint rebootReasons);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint sessionHandle);

        public static List<LockingProcessInfo> GetLockingProcesses(IEnumerable<string> paths)
        {
            if (Environment.OSVersion.Version.Major < 6)
            {
                return new List<LockingProcessInfo>();
            }

            var files = ExpandResources(paths).Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToArray();
            if (files.Length == 0)
            {
                return new List<LockingProcessInfo>();
            }

            uint session = 0;
            var key = new StringBuilder(33);
            var started = false;
            try
            {
                var startResult = RmStartSession(out session, 0, key);
                if (startResult != ErrorSuccess)
                {
                    return new List<LockingProcessInfo>();
                }

                started = true;
                var registerResult = RmRegisterResources(
                    session,
                    (uint)files.Length,
                    files,
                    0,
                    IntPtr.Zero,
                    0,
                    null);
                if (registerResult != ErrorSuccess)
                {
                    return new List<LockingProcessInfo>();
                }

                uint needed;
                uint count = 0;
                uint rebootReasons = 0;
                var listResult = RmGetList(session, out needed, ref count, IntPtr.Zero, ref rebootReasons);
                if (listResult != ErrorMoreData || needed == 0)
                {
                    return new List<LockingProcessInfo>();
                }

                var size = Marshal.SizeOf(typeof(RmProcessInfo));
                var buffer = Marshal.AllocHGlobal(checked(size * (int)needed));
                try
                {
                    count = needed;
                    listResult = RmGetList(session, out needed, ref count, buffer, ref rebootReasons);
                    if (listResult != ErrorSuccess)
                    {
                        return new List<LockingProcessInfo>();
                    }

                    var result = new List<LockingProcessInfo>();
                    for (var index = 0; index < count; index++)
                    {
                        var current = (RmProcessInfo)Marshal.PtrToStructure(IntPtr.Add(buffer, index * size), typeof(RmProcessInfo));
                        result.Add(new LockingProcessInfo
                        {
                            ProcessId = current.Process.ProcessId,
                            ApplicationName = current.ApplicationName ?? string.Empty,
                            ServiceName = current.ServiceName ?? string.Empty
                        });
                    }

                    return result
                        .GroupBy(item => item.ProcessId)
                        .Select(group => group.First())
                        .OrderBy(item => item.ProcessId)
                        .ToList();
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (DllNotFoundException)
            {
                return new List<LockingProcessInfo>();
            }
            catch (EntryPointNotFoundException)
            {
                return new List<LockingProcessInfo>();
            }
            catch (MarshalDirectiveException)
            {
                return new List<LockingProcessInfo>();
            }
            catch (OverflowException)
            {
                return new List<LockingProcessInfo>();
            }
            finally
            {
                if (started)
                {
                    try
                    {
                        RmEndSession(session);
                    }
                    catch (DllNotFoundException)
                    {
                    }
                    catch (EntryPointNotFoundException)
                    {
                    }
                }
            }
        }

        private static IEnumerable<string> ExpandResources(IEnumerable<string> paths)
        {
            foreach (var path in paths ?? Enumerable.Empty<string>())
            {
                if (File.Exists(path))
                {
                    yield return path;
                    continue;
                }

                if (!Directory.Exists(path) || Safety.IsReparsePoint(path))
                {
                    continue;
                }

                var pending = new Stack<string>();
                pending.Push(path);
                var visited = 0;
                while (pending.Count > 0 && visited < 5000)
                {
                    var current = pending.Pop();
                    if (Safety.IsReparsePoint(current))
                    {
                        continue;
                    }

                    IEnumerator<string> files = null;
                    try
                    {
                        files = Directory.EnumerateFiles(current).GetEnumerator();
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                    if (files != null)
                    {
                        try
                        {
                            while (visited < 5000)
                            {
                                bool moved;
                                string file = null;
                                try
                                {
                                    moved = files.MoveNext();
                                    if (moved)
                                    {
                                        file = files.Current;
                                    }
                                }
                                catch (IOException)
                                {
                                    break;
                                }
                                catch (UnauthorizedAccessException)
                                {
                                    break;
                                }

                                if (!moved)
                                {
                                    break;
                                }

                                if (!Safety.IsReparsePoint(file))
                                {
                                    yield return file;
                                    visited++;
                                }
                            }
                        }
                        finally
                        {
                            files.Dispose();
                        }
                    }

                    IEnumerator<string> directories = null;
                    try
                    {
                        directories = Directory.EnumerateDirectories(current).GetEnumerator();
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }

                    if (directories != null)
                    {
                        try
                        {
                            while (true)
                            {
                                bool moved;
                                string directory = null;
                                try
                                {
                                    moved = directories.MoveNext();
                                    if (moved)
                                    {
                                        directory = directories.Current;
                                    }
                                }
                                catch (IOException)
                                {
                                    break;
                                }
                                catch (UnauthorizedAccessException)
                                {
                                    break;
                                }

                                if (!moved)
                                {
                                    break;
                                }

                                if (!Safety.IsReparsePoint(directory))
                                {
                                    pending.Push(directory);
                                }
                            }
                        }
                        finally
                        {
                            directories.Dispose();
                        }
                    }
                }
            }
        }
    }
}
