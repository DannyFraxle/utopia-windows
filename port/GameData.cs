namespace Utopia;

/// <summary>Reading the original game's data files.</summary>
public static class GameData
{
    /// <summary>Decompress a packed file (the routine at 1ffe:0aec in u.mdg).</summary>
    public static byte[] Unpack(byte[] data)
    {
        var result = new List<byte>(data.Length * 3);
        int i = 0;
        int Next() => data[i++];
        void Copy(int distance, int count)
        {
            int start = result.Count - 1 - distance;
            for (int k = 0; k < count; k++) result.Add(result[start + k]);
        }

        while (true)
        {
            int c = Next();
            if (c == 0) return result.ToArray();
            if ((c & 0xC0) == 0)
            {
                int n = (c & 0x20) == 0 ? c : ((c & 0x1F) << 8 | Next()) + 0x20;
                while (n-- > 0) result.Add(data[i++]);
            }
            else if ((c & 0xC0) == 0x40)
            {
                int n = (c & 0x20) == 0 ? (c & 0x3F) + 3 : ((c & 0x1F) << 8 | Next()) + 0x24;
                byte value = data[i++];
                while (n-- > 0) result.Add(value);
            }
            else if ((c & 0xC0) == 0x80)
            {
                int length = (c & 0x20) != 0 ? 3 : 2;
                Copy((c & 0x1F) + length - 1, length);
            }
            else
            {
                int high = c & 0x3F;
                int distance = (high << 8 | Next()) & 0x3FF, length = (high >> 2) + 4;
                Copy(distance + length - 1, length);
            }
        }
    }
}
