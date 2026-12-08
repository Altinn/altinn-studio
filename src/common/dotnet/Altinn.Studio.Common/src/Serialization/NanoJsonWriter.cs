using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Minimal compact JSON writer backed by a <see cref="StringBuilder"/> with no external dependencies.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class NanoJsonWriter
{
    private readonly StringBuilder _sb;

    // Tracks whether the current container (object or array) already has at least one entry.
    private readonly List<bool> _hasItems = new();

    public NanoJsonWriter(int capacity = 256)
    {
        _sb = new StringBuilder(capacity);
    }

    public void WriteStartObject()
    {
        WriteValuePrefix();
        _sb.Append('{');
        _hasItems.Add(false);
    }

    public void WriteStartObject(string propertyName)
    {
        WritePropertyName(propertyName);
        _sb.Append('{');
        _hasItems.Add(false);
    }

    public void WriteEndObject()
    {
        PopContainer();
        _sb.Append('}');
    }

    public void WriteStartArray()
    {
        WriteValuePrefix();
        _sb.Append('[');
        _hasItems.Add(false);
    }

    public void WriteStartArray(string propertyName)
    {
        WritePropertyName(propertyName);
        _sb.Append('[');
        _hasItems.Add(false);
    }

    public void WriteEndArray()
    {
        PopContainer();
        _sb.Append(']');
    }

    public void WriteString(string propertyName, string value)
    {
        WritePropertyName(propertyName);
        WriteEscapedString(value);
    }

    public void WriteStringValue(string value)
    {
        WriteValuePrefix();
        WriteEscapedString(value);
    }

    public void WriteNumber(string propertyName, int value)
    {
        WritePropertyName(propertyName);
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    public void WriteNumber(string propertyName, long value)
    {
        WritePropertyName(propertyName);
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    public void WriteNumberValue(int value)
    {
        WriteValuePrefix();
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    public void WriteNumberValue(long value)
    {
        WriteValuePrefix();
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    public void WriteBoolean(string propertyName, bool value)
    {
        WritePropertyName(propertyName);
        _sb.Append(value ? "true" : "false");
    }

    public void WriteBooleanValue(bool value)
    {
        WriteValuePrefix();
        _sb.Append(value ? "true" : "false");
    }

    public void WriteNull(string propertyName)
    {
        WritePropertyName(propertyName);
        _sb.Append("null");
    }

    public void WriteNullValue()
    {
        WriteValuePrefix();
        _sb.Append("null");
    }

    public override string ToString() => _sb.ToString();

    private void WritePropertyName(string propertyName)
    {
        WriteValuePrefix();
        WriteEscapedString(propertyName);
        _sb.Append(':');
    }

    private void WriteValuePrefix()
    {
        if (_hasItems.Count == 0)
        {
            return;
        }

        int top = _hasItems.Count - 1;
        if (_hasItems[top])
        {
            _sb.Append(',');
        }
        else
        {
            _hasItems[top] = true;
        }
    }

    private void PopContainer()
    {
        if (_hasItems.Count == 0)
        {
            throw new InvalidOperationException("No open JSON container to close.");
        }

        _hasItems.RemoveAt(_hasItems.Count - 1);
    }

    private void WriteEscapedString(string value)
    {
        _sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    _sb.Append("\\\"");
                    break;
                case '\\':
                    _sb.Append("\\\\");
                    break;
                case '\b':
                    _sb.Append("\\b");
                    break;
                case '\f':
                    _sb.Append("\\f");
                    break;
                case '\n':
                    _sb.Append("\\n");
                    break;
                case '\r':
                    _sb.Append("\\r");
                    break;
                case '\t':
                    _sb.Append("\\t");
                    break;
                case < ' ':
                    _sb.Append("\\u");
                    _sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    _sb.Append(c);
                    break;
            }
        }

        _sb.Append('"');
    }
}
