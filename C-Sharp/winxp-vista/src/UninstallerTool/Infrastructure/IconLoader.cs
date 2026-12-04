using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace UninstallerTool.Infrastructure
{
    internal static class IconLoader
    {
        private const int CacheLimit = 256;

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, BitmapSource> Cache =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<string> CacheOrder = new Queue<string>();

        public static BitmapSource Load(string rawIcon, int size = 32)
        {
            var reference = Formatting.SplitIconReference(rawIcon);
            if (!Formatting.IsFile(reference.Path))
            {
                return null;
            }

            var key = reference.Path + "|" + reference.Index + "|" + size;
            lock (CacheLock)
            {
                if (Cache.TryGetValue(key, out var cached))
                {
                    return cached;
                }
            }

            BitmapSource image = null;
            var handle = NativeMethods.ExtractIcon(reference.Path, reference.Index, size);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    image = Imaging.CreateBitmapSourceFromHIcon(
                        handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    image.Freeze();
                }
                catch (ArgumentException)
                {
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                }
                finally
                {
                    NativeMethods.ReleaseIcon(handle);
                }
            }

            lock (CacheLock)
            {
                if (!Cache.ContainsKey(key))
                {
                    Cache[key] = image;
                    CacheOrder.Enqueue(key);
                }

                while (CacheOrder.Count > CacheLimit)
                {
                    var oldest = CacheOrder.Dequeue();
                    Cache.Remove(oldest);
                }
            }

            return image;
        }
    }
}
