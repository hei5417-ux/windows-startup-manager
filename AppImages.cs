using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace StartupManager {
    public static class AppImages {
        private const string AppsFolder = @"shell:AppsFolder\";
        private static readonly Regex PackageId = new Regex(@"^(?<family>[\w.\-]+_[A-Za-z0-9]+)![\w.\-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex ResourceIndex = new Regex(@",\s*(-?\d+)\s*$", RegexOptions.CultureInvariant);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize {
            public int Width, Height;
        }
        [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory {
            [PreserveSig] int GetImage(NativeSize size, uint flags, out IntPtr image);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid id,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, out IntPtr large, IntPtr small, uint count);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader {
            public uint Size;
            public int Width, Height;
            public ushort Planes, BitsPerPixel;
            public uint Compression, SizeImage;
            public int PixelsPerMeterX, PixelsPerMeterY;
            public uint ColorsUsed, ColorsImportant;
        }
        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint scanLines,
            [Out] byte[] pixels, ref BitmapHeader header, uint colors);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr bitmap);

        public static Dictionary<string, string> PackagedIcons() {
            var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object instance = null;
            try {
                instance = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
                dynamic shell = instance;
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                if (folder == null) return icons;
                try {
                    foreach (dynamic item in folder.Items()) {
                        try {
                            string id = item.ExtendedProperty("System.AppUserModel.ID") as string;
                            if (String.IsNullOrEmpty(id)) id = item.Path as string;
                            var match = PackageId.Match(id ?? "");
                            if (!match.Success) continue;
                            string family = match.Groups["family"].Value;
                            if (!icons.ContainsKey(family)) icons.Add(family, AppsFolder + id);
                        } catch (COMException) { }
                        finally { Marshal.FinalReleaseComObject(item); }
                    }
                } finally { Marshal.FinalReleaseComObject(folder); }
            } catch (COMException) { }
              catch (InvalidCastException) { }
            finally { if (instance != null) Marshal.FinalReleaseComObject(instance); }
            return icons;
        }

        public static string LocalReference(string value) {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string file = Engine.Expand(ResourceIndex.Replace(value, ""));
            if (String.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return null;
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension != ".ico" && extension != ".exe" && extension != ".dll" &&
                extension != ".mun" && extension != ".png" && extension != ".lnk") return null;
            if (value.TrimStart().StartsWith("@", StringComparison.Ordinal)) return null;
            var index = ResourceIndex.Match(value);
            return index.Success ? file + "," + index.Groups[1].Value : file;
        }

        public static Bitmap Load(string reference, int size) {
            if (String.IsNullOrEmpty(reference)) return null;
            try {
                if (reference.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase))
                    return PackageId.IsMatch(reference.Substring(AppsFolder.Length)) ? ShellImage(reference, size) : null;
                var match = ResourceIndex.Match(reference);
                string file = match.Success ? reference.Substring(0, match.Index) : reference;
                string disk = Path.GetPathRoot(file);
                if (String.IsNullOrEmpty(disk) || new DriveInfo(disk).DriveType != DriveType.Fixed || !File.Exists(file)) return null;
                if (Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) {
                    using (var image = Image.FromFile(file)) return new Bitmap(image, Math.Max(16, size), Math.Max(16, size));
                }
                int index;
                if (match.Success && Int32.TryParse(match.Groups[1].Value, out index) && index != 0) {
                    IntPtr handle = IntPtr.Zero;
                    try {
                        if (ExtractIconEx(file, index, out handle, IntPtr.Zero, 1) != 0 && handle != IntPtr.Zero)
                            return Icon.FromHandle(handle).ToBitmap();
                    } finally { if (handle != IntPtr.Zero) DestroyIcon(handle); }
                }
                if (Path.GetExtension(file).Equals(".ico", StringComparison.OrdinalIgnoreCase)) {
                    using (var icon = new Icon(file, size, size)) return icon.ToBitmap();
                }
                using (var icon = Icon.ExtractAssociatedIcon(file)) return icon == null ? null : icon.ToBitmap();
            } catch (Exception) { return null; }
        }

        private static Bitmap CopyShellBitmap(IntPtr handle) {
            int width, height;
            using (var rgb = Image.FromHbitmap(handle)) { width = rgb.Width; height = rgb.Height; }
            var header = new BitmapHeader { Size = (uint)Marshal.SizeOf(typeof(BitmapHeader)), Width = width, Height = -height,
                Planes = 1, BitsPerPixel = 32 };
            byte[] pixels = new byte[width * height * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            bool copied;
            try { copied = dc != IntPtr.Zero && GetDIBits(dc, handle, 0, (uint)height, pixels, ref header, 0) == height; }
            finally { if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc); }
            bool hasAlpha = false;
            if (copied) for (int i = 3; i < pixels.Length && !hasAlpha; i += 4) hasAlpha = pixels[i] != 0;
            if (!hasAlpha) return Image.FromHbitmap(handle);
            var image = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var data = image.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.WriteOnly, image.PixelFormat);
            try {
                for (int line = 0; line < height; line++)
                    Marshal.Copy(pixels, line * width * 4, IntPtr.Add(data.Scan0, line * data.Stride), width * 4);
            } finally { image.UnlockBits(data); }
            return image;
        }
        private static Bitmap ShellImage(string reference, int size) {
            IShellItemImageFactory factory;
            Guid id = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(reference, IntPtr.Zero, ref id, out factory) < 0 || factory == null) return null;
            IntPtr bitmap = IntPtr.Zero;
            try {
                if (factory.GetImage(new NativeSize { Width = size, Height = size }, 0x5, out bitmap) < 0 || bitmap == IntPtr.Zero)
                    return null;
                return CopyShellBitmap(bitmap);
            } finally {
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                Marshal.FinalReleaseComObject(factory);
            }
        }
    }
}
