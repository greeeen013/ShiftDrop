using System.Globalization;

namespace OpenShelf.Convert.Models;

/// <summary>Reads a text file line by line as raw bytes: models are millions of short lines, and a string for each would take minutes.</summary>
internal sealed class LineReader(Stream stream)
{
    private byte[] _buffer = new byte[1 << 20];
    private int _start, _end;
    private bool _done, _begun;

    /// <summary>The next line without its ending, valid until the next call. Any of CR, LF and CR LF ends one; blank lines are skipped.</summary>
    public bool Next(out ReadOnlySpan<byte> line)
    {
        while (true)
        {
            var at = _buffer.AsSpan(_start, _end - _start).IndexOfAny((byte)'\n', (byte)'\r');
            if (at >= 0)
            {
                line = _buffer.AsSpan(_start, at);
                _start += at + 1;
                if (line.IsEmpty) continue;
                return true;
            }
            if (_done)
            {
                line = _buffer.AsSpan(_start, _end - _start);
                _start = _end;
                return !line.IsEmpty;
            }
            Fill();
        }
    }

    private void Fill()
    {
        if (_start > 0)
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            _end -= _start;
            _start = 0;
        }
        if (_end == _buffer.Length)
        {
            // No text format has a line this long: this is something else with a model's extension.
            if (_buffer.Length >= 1 << 26) throw new InvalidDataException("A line never ends.");
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
        var read = stream.Read(_buffer, _end, _buffer.Length - _end);
        if (read == 0) _done = true;
        _end += read;
        // A byte-order mark is not part of the first word.
        if (!_begun && _end >= 3)
        {
            _begun = true;
            if (_buffer.AsSpan(0, _end).StartsWith("\uFEFF"u8)) _start = 3;
        }
    }

    /// <summary>Takes exactly <paramref name="target"/>.Length raw bytes following the last line (a binary part after a text header).</summary>
    public void ReadBytes(Span<byte> target)
    {
        var have = Math.Min(target.Length, _end - _start);
        _buffer.AsSpan(_start, have).CopyTo(target);
        _start += have;
        if (have < target.Length) stream.ReadExactly(target[have..]);
    }

    /// <summary>After a header that ended in CR LF, the LF is still there.</summary>
    public void SkipLineFeed()
    {
        if (_start == _end && !_done) Fill();
        if (_start < _end && _buffer[_start] == '\n' && _start > 0 && _buffer[_start - 1] == '\r') _start++;
    }
}

/// <summary>Words and numbers in a line. Always invariant: a decimal point is a point, whatever Windows is set to.</summary>
internal static class Words
{
    /// <summary>Takes the next word off <paramref name="line"/>; empty at the end.</summary>
    public static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> line)
    {
        var start = 0;
        while (start < line.Length && line[start] <= ' ') start++;
        var end = start;
        while (end < line.Length && line[end] > ' ') end++;
        var word = line[start..end];
        line = line[end..];
        return word;
    }

    public static double Number(ReadOnlySpan<byte> word)
    {
        if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return value;
        // Programs that format with the local settings write 1,5.
        if (word.Length is > 0 and < 64 && word.IndexOf((byte)',') is var comma and >= 0)
        {
            Span<byte> fixedWord = stackalloc byte[word.Length];
            word.CopyTo(fixedWord);
            fixedWord[comma] = (byte)'.';
            if (double.TryParse(fixedWord, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
        }
        // "nan" and "inf" as C writes them; the repair drops what uses them.
        if (word.Length is >= 3 and <= 12 && double.TryParse(System.Text.Encoding.ASCII.GetString(word).ToLowerInvariant() switch
            { "inf" or "+inf" => "Infinity", "-inf" => "-Infinity", "-nan" or "nan(ind)" or "-nan(ind)" => "NaN", _ => "" }, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
        throw new InvalidDataException("A number couldn’t be read.");
    }

    public static Vec3 Point(ref ReadOnlySpan<byte> line)
    {
        var x = Number(Take(ref line));
        var y = Number(Take(ref line));
        return new Vec3(x, y, Number(Take(ref line)));
    }

    public static int Integer(ReadOnlySpan<byte> word) =>
        int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : throw new InvalidDataException("A whole number couldn’t be read.");

    public static bool Is(ReadOnlySpan<byte> word, string text)
    {
        if (word.Length != text.Length) return false;
        for (var i = 0; i < text.Length; i++)
            if ((word[i] is >= (byte)'A' and <= (byte)'Z' ? word[i] + 32 : word[i]) != text[i]) return false;
        return true;
    }

    public static string? Text(ReadOnlySpan<byte> rest)
    {
        var text = System.Text.Encoding.UTF8.GetString(rest).Trim();
        return text.Length == 0 ? null : text;
    }
}

/// <summary>Writes text as UTF-8 bytes with invariant numbers, without a string for each.</summary>
internal sealed class Utf8Output(Stream stream) : IDisposable
{
    private readonly byte[] _buffer = new byte[1 << 16];
    private int _used;

    public Utf8Output Write(ReadOnlySpan<byte> text)
    {
        if (text.Length > _buffer.Length)
        {
            Flush();
            stream.Write(text);
            return this;
        }
        Reserve(text.Length);
        text.CopyTo(_buffer.AsSpan(_used));
        _used += text.Length;
        return this;
    }

    public Utf8Output Write(string text) => Write(System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>The shortest text that gives the same single-precision number, which is what slicers work in.</summary>
    public Utf8Output Number(double value)
    {
        Reserve(32);
        ((float)value + 0f).TryFormat(_buffer.AsSpan(_used), out var written, default, CultureInfo.InvariantCulture);
        _used += written;
        return this;
    }

    public Utf8Output Number(int value)
    {
        Reserve(16);
        value.TryFormat(_buffer.AsSpan(_used), out var written, default, CultureInfo.InvariantCulture);
        _used += written;
        return this;
    }

    private void Reserve(int count)
    {
        if (_used + count > _buffer.Length) Flush();
    }

    private void Flush()
    {
        stream.Write(_buffer, 0, _used);
        _used = 0;
    }

    public void Dispose() => Flush();
}
