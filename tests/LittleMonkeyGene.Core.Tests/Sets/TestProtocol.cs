namespace LittleMonkeyGene.Core.Tests.Sets;

/// <summary>
/// A protocol for tests of Core's entity sets: it takes <see langword="null"/>, an instance of the target type, and a
/// number that fits a numeric target, and refuses with its own exception.
/// </summary>
internal sealed class TestProtocol : AdapterProtocol
{
    public static readonly TestProtocol Instance = new();

    internal override bool TryConvert(object? value, Type target, out object? result)
    {
        result = null;
        if (value is null)
        {
            return !target.IsValueType || Nullable.GetUnderlyingType(target) is not null;
        }

        var underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (underlying.IsInstanceOfType(value))
        {
            result = value;
            return true;
        }

        return NumberConversion.TryConvert(value, underlying, out result);
    }

    internal override Exception BadValue(string message) => new TestProtocolException(message);

    internal override Exception NotACollection(string navigation) => new TestProtocolException("not a collection: " + navigation);
}

/// <summary>
/// The exception of <see cref="TestProtocol"/>.
/// </summary>
/// <param name="message">The message.</param>
internal sealed class TestProtocolException(string message) : Exception(message);
