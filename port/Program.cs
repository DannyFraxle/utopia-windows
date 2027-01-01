using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Utopia;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string root = FindRoot();
        string game = Path.Combine(root, "pc dos"), save = Path.Combine(root, "save");
        if (args.Length > 0 && args[0] == "--verify-music") return Sound.Verify.Run(game, save);

        bool scripted = args.Length > 0 && args[0] == "--script";
        var machine = new Machine(game, save);
        if (args.Length > 1 && args[0] == "--render-amiga") return Sound.RenderAmiga.Run(root, args[1]);
        int choice = Array.IndexOf(args, "--sound");
        // The window starts with the Amiga sound unless --sound gs asks otherwise (without the Amiga disk it is GS
        // anyway). Scripts have no audio output and stay on GS, whose player runs without one.
        bool amiga = choice >= 0 && choice + 1 < args.Length ? args[choice + 1].Equals("amiga", StringComparison.OrdinalIgnoreCase) : !scripted;
        using var sound = new Sound.SoundService(machine, root, amiga, !scripted);
        machine.Sound = sound;
        Launcher.Start(machine, Launcher.Language(args));

        if (scripted) return Script.Run(machine, args[1], args.Length > 2 ? args[2] : ".");

        ApplicationConfiguration.Initialize();
        Application.Run(new GameWindow(machine, sound));
        return 0;
    }

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "pc dos", "u.mdg"))) return d.FullName;
        throw new FileNotFoundException("Could not find the 'pc dos' folder above the program.");
    }
}

internal static class Screen_
{
    /// <summary>The current screen as a bitmap, whether text or graphics.</summary>
    public static Bitmap Capture(Machine machine, uint[] frame)
    {
        if (machine.Vga.Mode <= 3)
        {
            var text = new Bitmap(640, 400, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(text);
            using var font = new Font("Consolas", 12, GraphicsUnit.Pixel);
            g.Clear(Color.Black);
            for (int y = 0; y < 25; y++)
                for (int x = 0; x < 80; x++)
                {
                    byte c = machine.Ram[0xB8000 + (y * 80 + x) * 2];
                    if (c > 32 && c < 127) g.DrawString(((char)c).ToString(), font, Brushes.LightGray, x * 8 - 2, y * 16);
                }
            return text;
        }
        machine.Vga.Render(frame);
        var bitmap = new Bitmap(320, 200, PixelFormat.Format32bppArgb);
        Fill(bitmap, frame);
        return bitmap;
    }

    /// <summary>Copies ARGB pixels into a bitmap of the same size.</summary>
    public static void Fill(Bitmap bitmap, uint[] pixels)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy((int[])(object)pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
    }
}
