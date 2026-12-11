using System.Text;

namespace Pinnacle21.Define.Validator.Resources;

public interface IDefineLineReader : IDisposable
{
    string? GetLine(int lineNumber);
}

public sealed class NoopDefineLineReader : IDefineLineReader
{
    public string? GetLine(int lineNumber) => "";
    public void Dispose() { }
}

public sealed class DefaultDefineLineReader(string defineFile) : IDefineLineReader
{
    private static readonly char[] TrimCharacters = Enumerable.Range(0, 33).Select(value => (char)value).ToArray();
    public DefaultDefineLineReader(FileInfo defineFile) : this(defineFile.FullName) { }
    private JavaDefaultLineReader? reader;
    private int currentLine;
    private string? lastLine;

    public string? GetLine(int lineNumber)
    {
        try
        {
            if (reader is null || currentLine > lineNumber)
            {
                reader?.Dispose();
                reader = JavaDefaultLineReader.Open(defineFile);
                currentLine = 0;
            }
            if (currentLine == lineNumber) return lastLine;
            string? line;
            do
            {
                line = reader.ReadLine();
                if (line is not null) currentLine++;
            } while (line is not null && currentLine < lineNumber);
            return lastLine = line?.Trim(TrimCharacters);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => reader?.Dispose();

    private sealed class JavaDefaultLineReader : IDisposable
    {
        private readonly Stream stream;
        private readonly Encoding encoding;
        private int pushed = -1;

        private JavaDefaultLineReader(Stream stream, Encoding encoding)
        {
            this.stream = stream;
            this.encoding = encoding;
        }

        public static JavaDefaultLineReader Open(string path)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = (Encoding)Encoding.GetEncoding("GBK").Clone();
            encoding.DecoderFallback = DecoderFallback.ExceptionFallback;
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> prefix = stackalloc byte[3];
            var read = stream.Read(prefix);
            // BOMInputStream consumes a leading UTF-8 BOM before the charset decoder sees it.
            stream.Position = read >= 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF ? 3 : 0;
            return new JavaDefaultLineReader(stream, encoding);
        }

        public string? ReadLine()
        {
            var text = new StringBuilder();
            var character = ReadCharacter();
            if (character < 0) return null;
            while (character >= 0 && character is not ('\n' or '\r'))
            {
                text.Append((char)character);
                character = ReadCharacter();
            }
            if (character == '\r' && ReadCharacter() is not ('\n' or -1) and var next) pushed = next;
            return text.ToString();
        }

        private int ReadCharacter()
        {
            if (pushed >= 0)
            {
                var pending = pushed;
                pushed = -1;
                return pending;
            }
            var lead = stream.ReadByte();
            if (lead < 0) return -1;
            if (lead < 0x80) return lead;
            if (lead is 0x80 or 0xFF) return '\uFFFD';
            var trail = stream.ReadByte();
            if (trail < 0) return '\uFFFD';
            if (trail < 0x80 && trail is not (>= 0x40 and <= 0x7E))
            {
                pushed = trail;
                return '\uFFFD';
            }
            try
            {
                return encoding.GetString([(byte)lead, (byte)trail])[0];
            }
            catch (DecoderFallbackException)
            {
                return '\uFFFD';
            }
        }

        public void Dispose() => stream.Dispose();
    }
}
