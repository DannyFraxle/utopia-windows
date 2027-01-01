namespace Utopia;

/// <summary>
/// C# replacement for utopia.exe: starts the intro, then the game, with VGA graphics and Roland (GS) sound.
/// The old launcher's graphics and sound menus are gone.
/// </summary>
public static class Launcher
{
    public static void Start(Machine machine, char language)
    {
        // The command tail the programs expect: video, sound, language, 'M', text mode to restore, and which program.
        byte[] Tail(byte last) => new byte[] { (byte)'V', (byte)'R', (byte)language, (byte)'M', 3, last };
        machine.Dos.Next.Enqueue(("u.mdg", Tail((byte)'P')));
        machine.Dos.Load("i.mdg", Tail((byte)' '));
    }

    /// <summary>The game's language letter from "--language english|french|german|italian".</summary>
    public static char Language(string[] args)
    {
        int i = Array.IndexOf(args, "--language");
        return (i >= 0 && i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : "english") switch
        {
            "french" => 'f',
            "german" => 'g',
            "italian" => 'i',
            _ => 'e',
        };
    }
}
