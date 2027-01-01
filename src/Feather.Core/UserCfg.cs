using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Feather.Core;

/// <summary>
/// Lossless reader and writer for the sim's UserCfg.opt.
/// Values are changed in place on their own line, so everything Feather does not
/// understand, plus order, indentation and line endings, survives untouched.
/// </summary>
public sealed partial class UserCfg
{
    private readonly List<string> _lines;
    private readonly string _eol;
    private readonly bool _bom;
    private readonly Encoding _encoding;
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);

    private UserCfg(string text, bool bom, Encoding encoding)
    {
        _bom = bom;
        _encoding = encoding;
        _eol = text.Contains("\r\n") ? "\r\n" : "\n";
        _lines = [.. text.Split('\n').Select(l => l.TrimEnd('\r'))];

        var blocks = new List<string>();
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i].Trim();
            if (line.Length == 0) continue;
            if (line[0] == '{')
            {
                blocks.Add(line[1..].Trim());
            }
            else if (line == "}")
            {
                if (blocks.Count == 0) throw new InvalidDataException("UserCfg.opt closes a block that was never opened.");
                blocks.RemoveAt(blocks.Count - 1);
            }
            else
            {
                var key = line.Split([' ', '\t'], 2)[0];
                _index.TryAdd(string.Join('/', blocks.Append(key)), i);
            }
        }
        if (blocks.Count > 0) throw new InvalidDataException($"UserCfg.opt ends before its {blocks[^1]} block is closed.");
    }

    public static UserCfg Parse(string text) => new(text, false, new UTF8Encoding(false));

    public static UserCfg Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var body = bom ? bytes.AsSpan(3) : bytes;
        Encoding encoding = new UTF8Encoding(false, throwOnInvalidBytes: true);
        string text;
        try
        {
            text = encoding.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            // Latin-1 maps every byte to one character, so an unknown code page still round-trips.
            encoding = Encoding.Latin1;
            text = encoding.GetString(body);
        }
        return new UserCfg(text, bom, encoding);
    }

    public bool Has(string path) => _index.ContainsKey(path);

    public string? Get(string path)
    {
        if (!_index.TryGetValue(path, out var i)) return null;
        var parts = _lines[i].Trim().Split([' ', '\t'], 2);
        var value = parts.Length > 1 ? parts[1].Trim() : "";
        return value.Length > 1 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
    }

    /// <summary>Changes an existing value. Never adds a key the sim did not write itself.</summary>
    public bool Set(string path, string value)
    {
        if (!_index.TryGetValue(path, out var i)) return false;
        if (value.AsSpan().ContainsAny("\r\n{}\"")) throw new ArgumentException($"{value} is not a valid setting value.");
        var match = KeyValue().Match(_lines[i]);
        if (!match.Success) return false;
        var old = match.Groups[2].Value;
        var next = value;
        var dot = old.IndexOf('.');
        if (dot > 0 && IsNumber(old) && IsNumber(value))
        {
            next = double.Parse(value, CultureInfo.InvariantCulture)
                .ToString("F" + (old.Length - dot - 1), CultureInfo.InvariantCulture);
        }
        else if (old.StartsWith('"'))
        {
            next = $"\"{value}\"";
        }
        _lines[i] = match.Groups[1].Value + next + match.Groups[3].Value;
        return true;
    }

    public override string ToString() => string.Join(_eol, _lines);

    public byte[] ToBytes()
    {
        var body = _encoding.GetBytes(ToString());
        return _bom ? [.. Encoding.UTF8.Preamble, .. body] : body;
    }

    /// <summary>Writes through a temporary file so a crash can never leave a half-written config.</summary>
    public void Save(string path)
    {
        var temp = path + ".feather";
        File.WriteAllBytes(temp, ToBytes());
        try
        {
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    [GeneratedRegex(@"^(\s*\S+\s+)(.*?)(\s*)$")]
    private static partial Regex KeyValue();
}
