using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Win32;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal sealed class ServiceInfo
    {
        public string Name { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;
    }

    internal static class ServiceControlService
    {
        private const string ServicesPath = @"SYSTEM\CurrentControlSet\Services";

        public static List<ServiceInfo> FindRunningServices(ProgramEntry program)
        {
            var roots = ProcessService.ProgramPaths(program);
            if (roots.Count == 0)
            {
                return new List<ServiceInfo>();
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var views = Environment.Is64BitOperatingSystem
                ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                : new[] { RegistryView.Default };
            foreach (var view in views)
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var services = baseKey.OpenSubKey(ServicesPath))
                    {
                        if (services == null)
                        {
                            continue;
                        }

                        foreach (var serviceName in services.GetSubKeyNames())
                        {
                            try
                            {
                                using (var key = services.OpenSubKey(serviceName))
                                {
                                    if (key == null || IsDriver(key))
                                    {
                                        continue;
                                    }

                                    var imagePath = key.GetValue("ImagePath") as string;
                                    var executable = ResolveImagePath(imagePath);
                                    var matchesProgram = executable.Length > 0 && roots.Any(root => Safety.IsWithin(executable, root));
                                    if (!matchesProgram)
                                    {
                                        using (var parameters = key.OpenSubKey("Parameters"))
                                        {
                                            var serviceDll = parameters == null ? string.Empty : parameters.GetValue("ServiceDll") as string;
                                            var dllPath = ResolveServiceDllPath(serviceDll);
                                            matchesProgram = dllPath.Length > 0 && roots.Any(root => Safety.IsWithin(dllPath, root));
                                        }
                                    }

                                    if (matchesProgram)
                                    {
                                        names.Add(serviceName);
                                    }
                                }
                            }
                            catch (IOException)
                            {
                            }
                            catch (UnauthorizedAccessException)
                            {
                            }
                            catch (System.Security.SecurityException)
                            {
                            }
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (System.Security.SecurityException)
                {
                }
                catch (ArgumentException)
                {
                }
            }

            var result = new List<ServiceInfo>();
            foreach (var name in names)
            {
                try
                {
                    using (var controller = new ServiceController(name))
                    {
                        controller.Refresh();
                        if (controller.Status == ServiceControllerStatus.Running ||
                            controller.Status == ServiceControllerStatus.StartPending ||
                            controller.Status == ServiceControllerStatus.ContinuePending)
                        {
                            result.Add(new ServiceInfo
                            {
                                Name = name,
                                DisplayName = controller.DisplayName
                            });
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
                catch (System.Security.SecurityException)
                {
                }
            }

            return result.OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static List<string> StopServices(IEnumerable<ServiceInfo> services, TimeSpan timeout)
        {
            var errors = new List<string>();
            foreach (var service in services ?? Enumerable.Empty<ServiceInfo>())
            {
                try
                {
                    using (var controller = new ServiceController(service.Name))
                    {
                        controller.Refresh();
                        if (controller.Status == ServiceControllerStatus.Stopped)
                        {
                            continue;
                        }

                        if (!controller.CanStop)
                        {
                            errors.Add(service.DisplayName + " cannot be stopped");
                            continue;
                        }

                        controller.Stop();
                        controller.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
                        controller.Refresh();
                        if (controller.Status != ServiceControllerStatus.Stopped)
                        {
                            errors.Add(service.DisplayName + " did not stop");
                        }
                    }
                }
                catch (System.TimeoutException)
                {
                    errors.Add(service.DisplayName + " did not stop before the timeout");
                }
                catch (InvalidOperationException exception)
                {
                    errors.Add(service.DisplayName + ": " + exception.Message);
                }
                catch (System.ComponentModel.Win32Exception exception)
                {
                    errors.Add(service.DisplayName + ": " + exception.Message);
                }
                catch (System.Security.SecurityException exception)
                {
                    errors.Add(service.DisplayName + ": " + exception.Message);
                }
            }

            return errors;
        }

        private static bool IsDriver(RegistryKey key)
        {
            try
            {
                var value = key.GetValue("Type");
                if (value == null)
                {
                    return false;
                }

                var type = Convert.ToInt32(value);
                return (type & 0x3) != 0;
            }
            catch (Exception exception) when (exception is IOException ||
                                             exception is UnauthorizedAccessException ||
                                             exception is FormatException ||
                                             exception is InvalidCastException)
            {
                return true;
            }
        }

        private static string ResolveImagePath(string imagePath)
        {
            var text = Environment.ExpandEnvironmentVariables((imagePath ?? string.Empty).Trim());
            if (text.Length == 0)
            {
                return string.Empty;
            }

            var command = UninstallCommands.SplitWindowsCommand(text);
            if (command.Count == 0)
            {
                return string.Empty;
            }

            var path = command[0].Trim('"');
            if (!UninstallCommands.IsFullyQualifiedPath(path) || !File.Exists(path))
            {
                return string.Empty;
            }

            return Safety.NormalizePath(path);
        }

        private static string ResolveServiceDllPath(string serviceDll)
        {
            var path = Environment.ExpandEnvironmentVariables((serviceDll ?? string.Empty).Trim().Trim('"'));
            if (!UninstallCommands.IsFullyQualifiedPath(path) || !File.Exists(path))
            {
                return string.Empty;
            }

            return Safety.NormalizePath(path);
        }
    }
}
