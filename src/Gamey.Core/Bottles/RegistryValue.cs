using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Gamey.Core.Bottles;

/// <summary>A Windows registry value: text (REG_SZ) or a number (REG_DWORD).</summary>
public sealed class RegistryValue : IEquatable<RegistryValue>
{
    public const string Text = "text";
    public const string Dword = "dword";

    public string Kind { get; init; } = Text;
    /// <summary>The text, or the number in decimal.</summary>
    public string Data { get; init; } = "";

    public bool IsDword => Kind == Dword;
    public string WineType => IsDword ? "REG_DWORD" : "REG_SZ";

    public static RegistryValue FromText(string text) => new() { Kind = Text, Data = text };
    public static RegistryValue FromDword(uint number) => new() { Kind = Dword, Data = number.ToString(CultureInfo.InvariantCulture) };

    public static implicit operator RegistryValue(string text) => FromText(text);

    /// <summary>"2", "0x10" → number. False for anything else, negatives and values over 4294967295.</summary>
    public static bool TryParseNumber(string? text, out uint number)
    {
        number = 0;
        var t = text?.Trim() ?? "";
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(t.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number);
        return uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    public bool Equals(RegistryValue? o) => o is not null && o.Kind == Kind && o.Data == Data;
    public override bool Equals(object? o) => Equals(o as RegistryValue);
    public override int GetHashCode() => HashCode.Combine(Kind, Data);
    public override string ToString() => IsDword ? $"{Data} (dword)" : Data;
}

/// <summary>bottle.yml keeps text as a plain string (as before) and numbers as <c>{ dword: 2 }</c>, so older files still load.</summary>
public sealed class RegistryValueYaml : IYamlTypeConverter
{
    public bool Accepts(Type type) => type == typeof(RegistryValue);

    public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (parser.TryConsume<Scalar>(out var s)) return RegistryValue.FromText(s.Value);
        parser.Consume<MappingStart>();
        RegistryValue? result = null;
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;
            var value = parser.Consume<Scalar>().Value;
            if (key == RegistryValue.Dword && RegistryValue.TryParseNumber(value, out var n)) result = RegistryValue.FromDword(n);
            else throw new YamlException($"Unknown registry value '{key}: {value}'.");
        }
        return result ?? throw new YamlException("Empty registry value.");
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
    {
        var v = (RegistryValue)value!;
        if (!v.IsDword) { emitter.Emit(new Scalar(null, null, v.Data, ScalarStyle.DoubleQuoted, true, false)); return; }
        emitter.Emit(new MappingStart(null, null, true, MappingStyle.Flow));
        emitter.Emit(new Scalar(RegistryValue.Dword));
        emitter.Emit(new Scalar(v.Data));
        emitter.Emit(new MappingEnd());
    }
}
