// 生成 DMaster.ico：多尺寸、PNG 压缩的 ICO。
// 设计沿用托盘图标的蓝底圆 + 白色向下箭头，保证托盘/exe/任务栏/标题栏看着是同一个东西。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

namespace IconGen
{
    internal static class Program
    {
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

        // 品牌蓝：浅一点到深一点，小尺寸用纯色避免发灰
        private static readonly Color BlueTop = Color.FromArgb(0x4A, 0x96, 0xFF);
        private static readonly Color BlueBottom = Color.FromArgb(0x21, 0x68, 0xD9);
        private static readonly Color BlueFlat = Color.FromArgb(0x2D, 0x7F, 0xF9);

        private static void Main(string[] args)
        {
            var outPath = args.Length > 0 ? args[0] : "DMaster.ico";
            var pngs = new List<(int Size, byte[] Data)>();

            foreach (var size in Sizes)
            {
                using var bmp = Render(size);
                using var ms = new MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                pngs.Add((size, ms.ToArray()));
            }

            using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);

            // ICONDIR
            bw.Write((ushort)0);            // reserved
            bw.Write((ushort)1);            // type = icon
            bw.Write((ushort)pngs.Count);   // count

            // 先算好每张图的偏移，entries 固定 16 字节
            var offset = 6 + pngs.Count * 16;
            foreach (var (size, data) in pngs)
            {
                bw.Write((byte)(size >= 256 ? 0 : size));  // width（0 表示 256）
                bw.Write((byte)(size >= 256 ? 0 : size));  // height
                bw.Write((byte)0);        // colorCount
                bw.Write((byte)0);        // reserved
                bw.Write((ushort)1);      // planes
                bw.Write((ushort)32);     // bitCount
                bw.Write((uint)data.Length);
                bw.Write((uint)offset);
                offset += data.Length;
            }

            foreach (var (_, data) in pngs)
                bw.Write(data);

            Console.WriteLine($"wrote {outPath}  ({pngs.Count} sizes, {new FileInfo(outPath).Length} bytes)");
        }

        private static Bitmap Render(int size)
        {
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            // 圆留 0.5px 安全边，避免被裁
            var pad = size >= 32 ? 1.0f : 0.5f;
            var d = size - pad * 2;
            var rect = new RectangleF(pad, pad, d, d);

            // 大尺寸用渐变，小尺寸纯色（渐变在 16px 上会糊成一片）
            using (Brush bg = size >= 32
                ? new LinearGradientBrush(rect, BlueTop, BlueBottom, LinearGradientMode.Vertical)
                : new SolidBrush(BlueFlat))
            {
                g.FillEllipse(bg, rect);
            }

            // 箭头几何：按比例缩放
            var cx = size / 2f;
            var shaftTop = size * 0.255f;   // 竖线起点
            var tipY = size * 0.715f;       // 箭头尖
            var headY = size * 0.445f;      // 箭头两翼起点
            var headHalf = size * 0.185f;   // 箭头两翼半宽
            var stroke = Math.Max(size * 0.105f, size <= 16 ? 2.0f : 1.6f);

            // 底部托盘线（>=32 才画，小尺寸加了反而脏）
            using (var pen = new Pen(Color.FromArgb(size >= 32 ? 210 : 255, Color.White), Math.Max(stroke * 0.92f, 1.5f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                if (size >= 32)
                {
                    var baseY = size * 0.845f;
                    var halfW = size * 0.20f;
                    g.DrawLine(pen, cx - halfW, baseY, cx + halfW, baseY);
                }
            }

            using (var pen = new Pen(Color.White, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            })
            {
                // 竖线
                g.DrawLine(pen, cx, shaftTop, cx, tipY - stroke * 0.15f);
                // 两翼
                g.DrawLine(pen, cx - headHalf, headY, cx, tipY);
                g.DrawLine(pen, cx + headHalf, headY, cx, tipY);
            }

            return bmp;
        }
    }
}
