namespace WolvenKit.RED4.Types;

[RED("Variant")]
public class CVariant : IRedPrimitive, IEquatable<CVariant>
{
    private IRedType? _value;
    private string? _typeName;

    public IRedType? Value
    {
        get => _value;
        set
        {
            _value = value;
            if (value != null)
            {
                _typeName = null;
            }
        }
    }

    public string? TypeName
    {
        get => _value != null ? RedReflection.GetRedTypeFromCSType(_value.GetType(), Flags.Empty) : _typeName;
        set => _typeName = _value == null ? value : null;
    }

    public bool Equals(CVariant? other)
    {
        if (ReferenceEquals(null, other))
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_value != null || other._value != null)
        {
            return Equals(_value, other._value);
        }

        return string.Equals(_typeName, other._typeName, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj)
    {
        if (ReferenceEquals(null, obj))
        {
            return false;
        }

        if (ReferenceEquals(this, obj))
        {
            return true;
        }

        if (obj.GetType() != this.GetType())
        {
            return false;
        }

        return Equals((CVariant)obj);
    }

    public override int GetHashCode() =>
        _value != null
            ? _value.GetHashCode()
            : (_typeName != null ? _typeName.GetHashCode(StringComparison.Ordinal) : 0);
}