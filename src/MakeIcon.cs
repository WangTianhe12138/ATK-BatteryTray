// MakeIcon.cs —— 生成多尺寸 .ico（给 exe 资源用）
//
// 为什么要 exe 自带图标：Windows 通知横幅的左上角图标取自"开始菜单快捷方式 ->
// 图标 -> exe 资源"。exe 里没有图标资源时，横幅会显示一个默认的白色文档图标，
// 看起来像是没做完。给 exe 嵌一个胶囊电池图标，横幅就体面多了。
//
// 输出：build\AtkTray.ico（16/24/32/48/64/128/256，全部 PNG 压缩）

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AtkTray;

public class MakeIcon
{
    static readonly int[] Sizes = new int[] { 16, 24, 32, 48, 64, 128, 256 };

    public static void Main(string[] args)
    {
        string outPath = args.Length > 0 ? args[0] : "AtkTray.ico";

        byte[][] pngs = new byte[Sizes.Length][];
        for (int i = 0; i < Sizes.Length; i++)
        {
            // 应用图标用固定蓝色，区别于红/橙/绿电量色
            using (Bitmap bmp = BatteryIcon.RenderAppBitmap(Sizes[i]))
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                pngs[i] = ms.ToArray();
            }
        }

        using (FileStream fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
        using (BinaryWriter w = new BinaryWriter(fs))
        {
            // ICONDIR
            w.Write((ushort)0);            // reserved
            w.Write((ushort)1);            // type = icon
            w.Write((ushort)Sizes.Length);

            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                int sz = Sizes[i];
                w.Write((byte)(sz >= 256 ? 0 : sz));   // width  (0 = 256)
                w.Write((byte)(sz >= 256 ? 0 : sz));   // height
                w.Write((byte)0);                      // color count
                w.Write((byte)0);                      // reserved
                w.Write((ushort)1);                    // planes
                w.Write((ushort)32);                   // bit count
                w.Write(pngs[i].Length);
                w.Write(offset);
                offset += pngs[i].Length;
            }
            for (int i = 0; i < Sizes.Length; i++) w.Write(pngs[i]);
        }
        Console.WriteLine("wrote " + outPath + " (" + new FileInfo(outPath).Length + " bytes)");
    }
}
