using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LeanCore.Services;

namespace LeanCore.UI;

internal static class DwmHelper
{
    public static void ApplyDarkAcrylic(IntPtr hwnd, bool rounded = true, uint abgrTint = 0xCC1E1915)
    {
        try
        {
            int dark = 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            if (rounded)
            {
                int corner = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }

            var accent = new NativeMethods.AccentPolicy
            {
                AccentState = NativeMethods.AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = abgrTint,
                AnimationId = 0
            };

            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new NativeMethods.WindowCompositionAttributeData
                {
                    Attribute = 19,
                    Data = ptr,
                    SizeOfData = size
                };
                NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch
        {
        }
    }

    public static void ApplyDarkRoundedWindow(IntPtr hwnd)
    {
        try
        {
            int dark = 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int corner = NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch
        {
        }
    }

    public static Icon CreateLeafTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(24, 28, 36));
            using var ringPen = new Pen(Color.FromArgb(74, 222, 128), 2.2f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawEllipse(ringPen, 2, 2, 28, 28);

            using var leafPath = new GraphicsPath();
            leafPath.AddBezier(9, 22, 9, 10, 18, 7, 24, 8);
            leafPath.AddBezier(24, 8, 24, 18, 17, 24, 9, 22);
            using var leafBrush = new SolidBrush(Color.FromArgb(74, 222, 128));
            g.FillPath(leafBrush, leafPath);

            using var stemPen = new Pen(Color.FromArgb(20, 83, 45), 1.8f);
            g.DrawLine(stemPen, 10, 22, 20, 12);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
