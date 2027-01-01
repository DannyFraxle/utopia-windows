using System.Runtime.InteropServices;

namespace Utopia.Sound;

/// <summary>Streams 16-bit stereo audio to Windows on its own thread.</summary>
public sealed class WaveOutput : IDisposable
{
    private const int Frames = 1024, Buffers = 4, Done = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct Format { public short Tag, Channels; public int Rate, BytesPerSecond; public short Block, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public nint Data; public int Length, Recorded; public nint User; public int Flags, Loops; public nint Next, Reserved; }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out nint handle, int device, ref Format format, nint callback, nint instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint handle, nint header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(nint handle, nint header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint handle, nint header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(nint handle);
    [DllImport("winmm.dll")] private static extern int waveOutClose(nint handle);

    private readonly nint handle;
    private readonly nint[] headers = new nint[Buffers];
    private readonly Thread thread;
    private volatile bool stopping;

    public WaveOutput(Action<float[]> render)
    {
        var format = new Format { Tag = 1, Channels = 2, Rate = AmigaSound.Rate, BytesPerSecond = AmigaSound.Rate * 4, Block = 4, Bits = 16 };
        if (waveOutOpen(out handle, -1, ref format, 0, 0, 0) != 0)
        {
            handle = 0;
            Console.Error.WriteLine("could not open the audio device: there will be no Amiga sound");
            return;
        }
        int size = Marshal.SizeOf<Header>();
        for (int i = 0; i < Buffers; i++)
        {
            headers[i] = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(new Header { Data = Marshal.AllocHGlobal(Frames * 4), Length = Frames * 4 }, headers[i], false);
            waveOutPrepareHeader(handle, headers[i], size);
        }
        thread = new Thread(() =>
        {
            var mix = new float[Frames * 2];
            var pcm = new short[Frames * 2];
            var queued = new bool[Buffers];
            while (!stopping)
            {
                for (int i = 0; i < Buffers; i++)
                {
                    var header = Marshal.PtrToStructure<Header>(headers[i]);
                    if (queued[i] && (header.Flags & Done) == 0) continue;
                    render(mix);
                    for (int s = 0; s < mix.Length; s++) pcm[s] = (short)(Math.Clamp(mix[s], -1f, 1f) * 32767);
                    Marshal.Copy(pcm, 0, header.Data, pcm.Length);
                    waveOutWrite(handle, headers[i], size);
                    queued[i] = true;
                }
                Thread.Sleep(5);
            }
        }) { IsBackground = true, Name = "audio" };
        thread.Start();
    }

    public void Dispose()
    {
        if (handle == 0) return;
        stopping = true;
        thread.Join();
        waveOutReset(handle);
        foreach (nint h in headers)
        {
            var header = Marshal.PtrToStructure<Header>(h);
            waveOutUnprepareHeader(handle, h, Marshal.SizeOf<Header>());
            Marshal.FreeHGlobal(header.Data);
            Marshal.FreeHGlobal(h);
        }
        waveOutClose(handle);
    }
}
