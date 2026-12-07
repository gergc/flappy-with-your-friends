// Generates flappy.ico: a multi-size Windows icon (PNG-compressed entries)
// drawn as a yellow bird on a sky background with a green pipe accent.
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

int[] Sizes = { 16, 24, 32, 48, 64, 128, 256 };
string outPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "flappy.ico");
outPath = Path.GetFullPath(outPath);

var images = new List<byte[]>();
foreach (int s in Sizes)
{
    using var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bmp))
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        DrawIcon(g, s);
    }
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    images.Add(ms.ToArray());
}

// Assemble the ICO container: ICONDIR + ICONDIRENTRY[] + PNG blobs.
using var outMs = new MemoryStream();
using var w = new BinaryWriter(outMs);
w.Write((ushort)0);          // reserved
w.Write((ushort)1);          // type: icon
w.Write((ushort)Sizes.Length);

int offset = 6 + 16 * Sizes.Length;
for (int i = 0; i < Sizes.Length; i++)
{
    w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i])); // width (0 = 256)
    w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i])); // height
    w.Write((byte)0);       // palette
    w.Write((byte)0);       // reserved
    w.Write((ushort)1);     // planes
    w.Write((ushort)32);    // bpp
    w.Write((uint)images[i].Length);
    w.Write((uint)offset);
    offset += images[i].Length;
}
foreach (var img in images) w.Write(img);

File.WriteAllBytes(outPath, outMs.ToArray());
Console.WriteLine($"Wrote {outPath} ({new FileInfo(outPath).Length} bytes, {Sizes.Length} sizes)");

static void DrawIcon(Graphics g, int s)
{
    float u = s / 256f; // work in 256-unit space

    // Sky background (rounded square)
    using (var path = RoundedRect(0, 0, s, s, 40 * u))
    using (var sky = new LinearGradientBrush(new RectangleF(0, 0, s, s),
               Color.FromArgb(142, 214, 223), Color.FromArgb(96, 180, 200), LinearGradientMode.Vertical))
        g.FillPath(sky, path);

    // Green pipe, bottom-right
    using (var pipe = new SolidBrush(Color.FromArgb(122, 197, 74)))
    using (var pipeEdge = new Pen(Color.FromArgb(61, 112, 28), Math.Max(1f, 4 * u)))
    {
        g.FillRectangle(pipe, 196 * u, 120 * u, 44 * u, 136 * u);
        g.FillRectangle(pipe, 188 * u, 100 * u, 60 * u, 26 * u);
        g.DrawRectangle(pipeEdge, 196 * u, 126 * u, 44 * u, 130 * u);
        g.DrawRectangle(pipeEdge, 188 * u, 100 * u, 60 * u, 26 * u);
    }

    // Bird body
    using (var body = new SolidBrush(Color.FromArgb(255, 212, 59)))
    using (var outline = new Pen(Color.FromArgb(201, 147, 42), Math.Max(1f, 6 * u)))
    using (var wing = new SolidBrush(Color.FromArgb(250, 176, 5)))
    using (var white = new SolidBrush(Color.White))
    using (var black = new SolidBrush(Color.FromArgb(34, 34, 34)))
    using (var beak = new SolidBrush(Color.FromArgb(255, 112, 67)))
    {
        g.FillEllipse(body, 40 * u, 70 * u, 150 * u, 120 * u);
        g.DrawEllipse(outline, 40 * u, 70 * u, 150 * u, 120 * u);

        g.FillEllipse(wing, 55 * u, 115 * u, 70 * u, 45 * u);
        g.DrawEllipse(outline, 55 * u, 115 * u, 70 * u, 45 * u);

        g.FillEllipse(white, 130 * u, 85 * u, 44 * u, 44 * u);
        g.FillEllipse(black, 146 * u, 97 * u, 20 * u, 20 * u);

        Point[] beakTri = { new((int)(180 * u), (int)(125 * u)), new((int)(230 * u), (int)(140 * u)), new((int)(180 * u), (int)(158 * u)) };
        g.FillPolygon(beak, beakTri);
        g.DrawPolygon(outline, beakTri);
    }
}

static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
{
    var p = new GraphicsPath();
    p.AddArc(x, y, r * 2, r * 2, 180, 90);
    p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
    p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
    p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
    p.CloseFigure();
    return p;
}