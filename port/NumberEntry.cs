namespace Utopia;

/// <summary>
/// The game's "ENTER NEW VALUE" boxes. They all go through one routine (1120:6D78), which waits for
/// keys in a loop with the digits typed so far at DS:00EE. While it waits, this can tell which box is
/// open and put a different number in it; the game then checks and uses it as if it had been typed.
/// </summary>
internal sealed class NumberEntry(Machine machine)
{
    private const ushort Data = 0x0142, Digits = 0xEE, Length = 0xFD70, MoneyLow = 0x1ED1;
    private const ushort Waiting = 0x6DA1, Redraw = 0x6DD5;
    private const int MostMoney = 9_999_999;

    // Where the routine was called from, which says what the number is for.
    private const ushort ThingCount = 0x9EDD, Quota = 0xA8D4, Spying = 0xB903, Report = 0xBF88,
        Retained = 0xC153, Tax = 0xC1D0, Grant = 0xC237;

    private long seen = long.MinValue / 2;
    private ushort caller;
    private int digitsAllowed, which;
    private int? wanted;

    private Cpu Cpu => machine.Cpu;

    // The loops in which the screens with values to click wait for a click.
    private const ushort Workforce = 0xA818, Spy = 0xB889, Trade = 0xC0B7;
    private long screenSeen = long.MinValue / 2;
    private ushort screen;

    /// <summary>The loop tops that Watch must be told about, besides the wait for digits.</summary>
    public static bool Watches(ushort ip) => ip is Waiting or Workforce or Spy or Trade;

    /// <summary>Tells one screen of values from another: 0 if none is up.</summary>
    public int Screen => !Active && machine.Count - screenSeen < machine.Rate / 2 ? screen : 0;

    /// <summary>
    /// Where a click starts a number being asked for, on the game's 320 x 200 screen: the areas the game
    /// itself tests, across the window it has up.
    /// </summary>
    public IEnumerable<Rectangle> Clickable(Rectangle window)
    {
        int left = window.Left + 4, right = window.Right - 4;
        Rectangle Row(int from, int top, int to, int height = 9) => Rectangle.FromLTRB(from, top, to, top + height);
        switch (Screen)
        {
            case Workforce:
                for (int i = 0; i < 10; i++)
                    if (i != 6) yield return Row(left, 40 + 9 * i, right);      // the seventh line is the gap
                break;
            case Spy:
                yield return Row(left, 29, right);
                break;
            case Trade:
                for (int i = 0; i < 6; i++) yield return Row(left, 54 + 9 * i, right);   // what the commander keeps
                yield return Row(left, 124, 129, 19);                                    // income tax
                yield return Row(129, 124, right);                                       // military grant
                yield return Row(129, 133, right, 10);                                   // civilian grant
                break;
        }
    }

    /// <summary>A number is being asked for.</summary>
    public bool Active => machine.Count - seen < machine.Rate / 5;

    /// <summary>Where the digits appear on the game's 320 x 200 screen.</summary>
    public Point Place => new(Word(0x3BC8), Word(0x3BCA));

    /// <summary>The number of digits there is room for.</summary>
    public int Room => digitsAllowed;

    /// <summary>What is in the box, or what the value was if nothing has been typed.</summary>
    public int Value => wanted ?? Typed() ?? Current();

    /// <summary>The largest number worth entering.</summary>
    public int Maximum
    {
        get
        {
            int most = (int)Math.Pow(10, Math.Clamp(digitsAllowed, 1, 7)) - 1;
            return caller switch
            {
                Tax => 20,                                   // the game's own limits
                Retained => 100,
                Spying or Grant => Math.Min(most, Money),    // these are paid there and then
                _ => most,
            };
        }
    }

    /// <summary>A payment rather than a setting: worth counting in bigger steps.</summary>
    public bool IsMoney => caller is Spying or Grant;

    public int Money
    {
        get => machine.Read16(Data, MoneyLow) | machine.Read16(Data, MoneyLow + 2) << 16;
        set
        {
            machine.Write16(Data, MoneyLow, (ushort)value);
            machine.Write16(Data, MoneyLow + 2, (ushort)(value >> 16));
        }
    }

    /// <summary>The cheat: fills the money up to the most the game can show.</summary>
    public void FillMoney()
    {
        if (Money < MostMoney) Money = MostMoney;
    }

    public void Set(int value) => wanted = Math.Clamp(value, 0, Maximum);

    /// <summary>Called before each instruction of the game's.</summary>
    public void Watch()
    {
        if (Cpu.IP != Waiting)
        {
            screen = Cpu.IP;
            screenSeen = machine.Count;
            return;
        }
        ushort from = machine.Read16(Cpu.S[Cpu.SS], Cpu.R[Cpu.SP]);
        if (from is not (ThingCount or Quota or Spying or Report or Retained or Tax or Grant)) return;   // a name, not a number
        seen = machine.Count;
        caller = from;
        digitsAllowed = Cpu.R[Cpu.CX];
        // The caller keeps the row it is changing on the stack, above the return address.
        which = from is Retained or Quota ? machine.Read16(Cpu.S[Cpu.SS], (ushort)(Cpu.R[Cpu.SP] + 2)) : 0;

        if (wanted is not int value) return;
        wanted = null;
        string text = value.ToString();
        if (text.Length > digitsAllowed) return;
        for (int i = 0; i < text.Length; i++) machine.Write8(Data, (ushort)(Digits + i), (byte)text[i]);
        machine.Write16(Data, Length, (ushort)text.Length);
        Cpu.R[Cpu.SI] = (ushort)(Digits + text.Length);
        Cpu.IP = Redraw;                                     // as after a digit: adds the cursor and draws it
    }

    private int Word(ushort offset) => machine.Read16(Data, offset);

    private int? Typed()
    {
        int length = Word(Length);
        if (length is <= 0 or > 7) return null;
        int value = 0;
        for (int i = 0; i < length; i++)
        {
            int digit = machine.Read16(Data, (ushort)(Digits + i)) & 255;
            if (digit is < '0' or > '9') return null;
            value = value * 10 + digit - '0';
        }
        return value;
    }

    private int Current() => caller switch
    {
        Tax => Word(0x2CF7),
        Retained => Word((ushort)(0x2CDD + 2 * which)),
        Quota => Word((ushort)(0x2CFD + 2 * which)),
        _ => 0,                                             // payments start from nothing
    };
}
