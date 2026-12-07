using ImageMagick;

if (args is not [var assetsDirectory]) throw new ArgumentException("Supply the application's Assets directory.");
var directory = Path.GetFullPath(assetsDirectory);
var master = Path.Combine(directory, "photoarchive.svg");
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var frames = sizes.Select(size =>
{
    using var image = new MagickImage(master, new MagickReadSettings { BackgroundColor = MagickColors.Transparent, Density = new Density(384) });
    image.Resize((uint)size, (uint)size);
    image.Strip();
    image.Format = MagickFormat.Png32;
    return image.ToByteArray();
}).ToArray();
File.WriteAllBytes(Path.Combine(directory, "photoarchive.png"), frames[^1]);
using var output = File.Create(Path.Combine(directory, "photoarchive.ico"));
using var writer = new BinaryWriter(output);
writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)frames.Length);
var offset = 6 + frames.Length * 16;
for (var index = 0; index < frames.Length; index++)
{
    writer.Write((byte)(sizes[index] == 256 ? 0 : sizes[index]));
    writer.Write((byte)(sizes[index] == 256 ? 0 : sizes[index]));
    writer.Write((byte)0); writer.Write((byte)0);
    writer.Write((ushort)1); writer.Write((ushort)32);
    writer.Write(frames[index].Length); writer.Write(offset);
    offset += frames[index].Length;
}
foreach (var frame in frames) writer.Write(frame);
Console.WriteLine("Generated PNG and nine-frame ICO from the SVG master.");
