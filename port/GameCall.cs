namespace Utopia;

/// <summary>
/// Runs one of the original game's routines on request, for the jobs not yet rewritten in C#.
/// </summary>
internal static class GameCall
{
    private const ushort Code = 0x1120, Data = 0x0142;
    private const ushort MainLoop = 0x0083;     // once a frame, between one thing and the next
    private const ushort Return = 0xFFFE;       // an address the game never runs: reaching it means "done"
    private const int Patience = 2_000_000;     // instructions, about half a second of game time

    /// <summary>
    /// Waits for the game's main loop, calls the routine with the registers that setup gives, and puts
    /// everything back. False if the game is not in its main loop (a menu is open, or no level).
    /// </summary>
    public static bool Run(Machine machine, ushort routine, Action<Cpu> setup)
    {
        var cpu = machine.Cpu;
        for (int i = 0; !(cpu.S[Cpu.CS] == Code && cpu.IP == MainLoop); i++)
        {
            if (i >= Patience || machine.Exited) return false;
            machine.Run(1);
        }

        var registers = (ushort[])cpu.R.Clone();
        var segments = (ushort[])cpu.S.Clone();
        ushort flags = cpu.Flags;

        cpu.S[Cpu.DS] = Data;
        setup(cpu);
        ushort stack = cpu.R[Cpu.SP];
        cpu.Push(Return);
        cpu.IP = routine;
        bool returned = false;
        for (int i = 0; i < Patience && !machine.Exited && !returned; i++)
        {
            machine.Run(1);
            returned = cpu.S[Cpu.CS] == Code && cpu.IP == Return && cpu.R[Cpu.SP] == stack;
        }

        registers.CopyTo(cpu.R, 0);
        segments.CopyTo(cpu.S, 0);
        cpu.Flags = flags;
        cpu.IP = MainLoop;
        return returned;
    }
}
