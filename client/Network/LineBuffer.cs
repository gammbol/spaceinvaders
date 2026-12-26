using System.Text;

namespace SpaceInvadersClient.Network;

// TCP является потоком: выделяем строки по LF до декодирования UTF-8.
public sealed class LineBuffer
{
    private readonly List<byte> buffer = new();
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    public bool HasPartial => buffer.Count > 0;

    public IEnumerable<string> Feed(byte[] data, int count)
    {
        for (int i = 0; i < count; i++)
        {
            byte b = data[i];
            if (b == (byte)'\n')
            {
                if (buffer.Count > 0 && buffer[^1] == (byte)'\r')
                    buffer.RemoveAt(buffer.Count - 1);
                if (buffer.Count == 0)
                    throw new InvalidDataException("Пустое сообщение сервера.");
                string line = Utf8.GetString(buffer.ToArray());
                buffer.Clear();
                yield return line;
            }
            else
            {
                // Защитный лимит входящих снимков клиента.
                if (b == 0 || buffer.Count >= 1024 * 1024)
                    throw new InvalidDataException("Некорректная строка протокола.");
                buffer.Add(b);
            }
        }
    }
}
