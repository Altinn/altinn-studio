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

    // Bitmask for container depths 0..63 (bit i = whether container at depth i already has an item).
    // Spills to _overflow only when nesting exceeds 64 levels.
    private ulong _hasItemsMask;
    private int _depth;
    private List<bool>? _overflow;

    // Whether the container at each depth is an array, kept in the same way.
    private ulong _isArrayMask;
    private List<bool>? _overflowIsArray;
    private bool _hasRoot;

    /// <summary>A writer whose buffer has room for <paramref name="capacity"/> characters before it grows.</summary>
    public NanoJsonWriter(int capacity = 256)
    {
        _sb = new StringBuilder(capacity);
    }

    /// <summary>Starts an object as the document or as an item of an array.</summary>
    public void WriteStartObject()
    {
        BeforeValue();
        _sb.Append('{');
        PushContainer(isArray: false);
    }

    /// <summary>Starts an object as the value of a property.</summary>
    public void WriteStartObject(string propertyName)
    {
        WritePropertyName(propertyName);
        _sb.Append('{');
        PushContainer(isArray: false);
    }

    /// <summary>Ends the object that was started last.</summary>
    public void WriteEndObject()
    {
        PopContainer(isArray: false);
        _sb.Append('}');
    }

    /// <summary>Starts an array as the document or as an item of an array.</summary>
    public void WriteStartArray()
    {
        BeforeValue();
        _sb.Append('[');
        PushContainer(isArray: true);
    }

    /// <summary>Starts an array as the value of a property.</summary>
    public void WriteStartArray(string propertyName)
    {
        WritePropertyName(propertyName);
        _sb.Append('[');
        PushContainer(isArray: true);
    }

    /// <summary>Ends the array that was started last.</summary>
    public void WriteEndArray()
    {
        PopContainer(isArray: true);
        _sb.Append(']');
    }

    /// <summary>Writes a property whose value is a string.</summary>
    public void WriteString(string propertyName, string value)
    {
        WritePropertyName(propertyName);
        WriteEscapedString(value);
    }

    /// <summary>Writes a string as the document or as an item of an array.</summary>
    public void WriteStringValue(string value)
    {
        BeforeValue();
        WriteEscapedString(value);
    }

    /// <summary>Writes a property whose value is a whole number.</summary>
    public void WriteNumber(string propertyName, int value)
    {
        WritePropertyName(propertyName);
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a property whose value is a whole number.</summary>
    public void WriteNumber(string propertyName, long value)
    {
        WritePropertyName(propertyName);
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a whole number as the document or as an item of an array.</summary>
    public void WriteNumberValue(int value)
    {
        BeforeValue();
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a whole number as the document or as an item of an array.</summary>
    public void WriteNumberValue(long value)
    {
        BeforeValue();
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes a property whose value is <c>true</c> or <c>false</c>.</summary>
    public void WriteBoolean(string propertyName, bool value)
    {
        WritePropertyName(propertyName);
        _sb.Append(value ? "true" : "false");
    }

    /// <summary>Writes <c>true</c> or <c>false</c> as the document or as an item of an array.</summary>
    public void WriteBooleanValue(bool value)
    {
        BeforeValue();
        _sb.Append(value ? "true" : "false");
    }

    /// <summary>Writes a property whose value is <c>null</c>.</summary>
    public void WriteNull(string propertyName)
    {
        WritePropertyName(propertyName);
        _sb.Append("null");
    }

    /// <summary>Writes <c>null</c> as the document or as an item of an array.</summary>
    public void WriteNullValue()
    {
        BeforeValue();
        _sb.Append("null");
    }

    /// <summary>The JSON written so far.</summary>
    public override string ToString() => _sb.ToString();

    private void WritePropertyName(string propertyName)
    {
        if (_depth == 0 || TopIsArray)
        {
            throw new InvalidOperationException("A property can only be written in a JSON object.");
        }

        WriteSeparator();
        WriteEscapedString(propertyName);
        _sb.Append(':');
    }

    // Before a value that has no property name, which is the document or an item of an array.
    private void BeforeValue()
    {
        if (_depth == 0)
        {
            if (_hasRoot)
            {
                throw new InvalidOperationException("The JSON document already has its value.");
            }

            _hasRoot = true;
            return;
        }

        if (!TopIsArray)
        {
            throw new InvalidOperationException("A value in a JSON object needs a property name.");
        }

        WriteSeparator();
    }

    private bool TopIsArray
    {
        get
        {
            int top = _depth - 1;
            return top < 64 ? (_isArrayMask & (1UL << top)) != 0 : _overflowIsArray is { } kinds && kinds[top - 64];
        }
    }

    private void PushContainer(bool isArray)
    {
        if (_depth < 64)
        {
            ulong bit = 1UL << _depth;
            _hasItemsMask &= ~bit;
            _isArrayMask = isArray ? _isArrayMask | bit : _isArrayMask & ~bit;
        }
        else
        {
            _overflow ??= new List<bool>();
            _overflow.Add(false);
            _overflowIsArray ??= new List<bool>();
            _overflowIsArray.Add(isArray);
        }

        _depth++;
    }

    // Writes the comma between two entries of the open container.
    private void WriteSeparator()
    {
        int top = _depth - 1;
        if (top < 64)
        {
            ulong bit = 1UL << top;
            if ((_hasItemsMask & bit) != 0)
            {
                _sb.Append(',');
            }
            else
            {
                _hasItemsMask |= bit;
            }
        }
        else if (_overflow is not null)
        {
            int idx = top - 64;
            if (_overflow[idx])
            {
                _sb.Append(',');
            }
            else
            {
                _overflow[idx] = true;
            }
        }
    }

    // Refuses to close what is not open, and leaves the writer as it was, so that the right call can still follow.
    private void PopContainer(bool isArray)
    {
        if (_depth == 0)
        {
            throw new InvalidOperationException("No open JSON container to close.");
        }

        if (TopIsArray != isArray)
        {
            throw new InvalidOperationException(
                isArray
                    ? "The open JSON container is an object, not an array."
                    : "The open JSON container is an array, not an object."
            );
        }

        _depth--;
        if (_depth >= 64)
        {
            _overflow?.RemoveAt(_overflow.Count - 1);
            _overflowIsArray?.RemoveAt(_overflowIsArray.Count - 1);
        }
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
