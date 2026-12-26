using System.Drawing;
using System.Drawing.Imaging;

namespace ArkAdmin.Game;

// The classic UE console draws a full-width separator above its editable line.
// Geometry only locates a candidate. Console-specific autocomplete is verified before every submission.
internal sealed record ConsoleLine(Rectangle Region, Rectangle Client)
{
    private static Bitmap Capture(Rectangle area)
    {
        var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    public static ConsoleLine? Locate(GameWindow target, CancellationToken token)
    {
        target.CheckFocus(token);
        var client = target.ClientBounds();
        if (client.Width < 300 || client.Height < 160) return null;
        using var frame = Capture(client);
        target.CheckFocus(token);
        int[] xs = [client.Width / 6, client.Width / 3, client.Width / 2, client.Width * 2 / 3, client.Width * 5 / 6, client.Width - 12];
        for (var y = client.Height - 7; y >= 2; y--)
        {
            var edge = frame.GetPixel(xs[0], y);
            if (edge.R is < 52 or > 244 || Math.Abs(edge.R - edge.G) > 14 || Math.Abs(edge.R - edge.B) > 14) continue;
            int level = edge.R;
            bool separator = xs.All(x =>
            {
                var c = frame.GetPixel(x, y);
                return Math.Abs(c.R - level) < 13 && Math.Abs(c.G - level) < 13 && Math.Abs(c.B - level) < 13;
            });
            if (!separator) continue;
            if (xs.Count(x => Brightness(frame.GetPixel(x, y + 4)) < level - 22) < xs.Length - 1) continue;

            int height = 0;
            int limit = Math.Min(Math.Clamp(client.Width / 29, 24, 80), client.Height - y - 2);
            for (int row = 0; row < limit; row++)
            {
                if (row > 5 && xs.Count(x => Brightness(frame.GetPixel(x, y + 2 + row)) < level - 16) < xs.Length - 2) break;
                height++;
            }
            if (height < 6) continue;
            var band = new Rectangle(0, y + 2, Math.Min(client.Width / 2, 480), height);
            int[] ink = Columns(frame, band);
            int first = Array.FindIndex(ink, n => n >= 2);
            if (first < 0 || first > Math.Max(50, client.Width / 16)) continue;
            band.Offset(client.Location);
            return new(band, client);
        }
        return null;
    }

    public int[] Read(GameWindow target, CancellationToken token)
    {
        target.CheckFocus(token);
        if (Client != target.ClientBounds())
            throw new InvalidOperationException("游戏窗口大小或位置已改变，请重试。");
        using var frame = Capture(Region);
        var values = Columns(frame, new(0, 0, frame.Width, frame.Height));
        target.CheckFocus(token);
        return values;
    }

    private static int Brightness(Color c) => Math.Max(c.R, Math.Max(c.G, c.B));

    private static int[] Columns(Bitmap image, Rectangle band)
    {
        var values = new int[band.Width];
        for (int y = band.Top; y < band.Bottom; y++)
        {
            int bg = Brightness(image.GetPixel(band.Right - 2, y));
            int threshold = Math.Max(95, bg + 47);
            for (int x = 0; x < values.Length; x++)
                if (Brightness(image.GetPixel(band.Left + x, y)) > threshold) values[x]++;
        }
        // A blinking underscore and isolated bright pixels carry no useful letter shape.
        for (int x = 0; x < values.Length; x++)
            if (values[x] <= 1) values[x] = 0;
        return values;
    }

    public static int Difference(int[] a, int[] b)
    {
        int delta = 0;
        for (int i = 0; i < a.Length; i++) delta += Math.Abs(a[i] - b[i]);
        return delta;
    }
}
