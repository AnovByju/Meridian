using System.Globalization;

namespace Meridian.Core.Engine;

public static partial class AddressBarParser
{
    public static bool TryCalculate(string input, out decimal result)
    {
        result = 0;
        if (input.Length is 0 or > 128) return false;
        var expression = input.AsSpan().Trim();
        var explicitCalculation = !expression.IsEmpty && expression[0] == '=';
        if (explicitCalculation) expression = expression[1..];
        var reader = new CalculatorReader(expression);
        try
        {
            var value = reader.Expression();
            if (!reader.AtEnd || (!explicitCalculation && !reader.HasBinaryOperator)) return false;
            result = value;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArithmeticException)
        {
            return false;
        }
    }

    private ref struct CalculatorReader
    {
        private readonly ReadOnlySpan<char> text;
        public CalculatorReader(ReadOnlySpan<char> text) => this.text = text;
        private int _offset;
        public bool HasBinaryOperator { get; private set; }
        public bool AtEnd { get { SkipWhiteSpace(); return _offset == text.Length; } }

        public decimal Expression(int minPrecedence = 0, int depth = 0)
        {
            if (depth > 16) throw new FormatException();
            SkipWhiteSpace();
            var token = Peek();
            decimal left;
            if (token is '+' or '-')
            {
                _offset++;
                left = Expression(3, depth + 1);
                if (token == '-') left = -left;
            }
            else if (token == '(')
            {
                _offset++;
                left = Expression(0, depth + 1);
                SkipWhiteSpace();
                if (Peek() != ')') throw new FormatException();
                _offset++;
            }
            else left = ReadNumber();

            while (true)
            {
                SkipWhiteSpace();
                token = Peek();
                var precedence = token switch
                {
                    '+' or '-' => 1,
                    '*' or '/' or '%' => 2,
                    '^' => 3,
                    _ => -1
                };
                if (precedence < minPrecedence) return left;
                HasBinaryOperator = true;
                _offset++;
                var right = Expression(precedence + (token == '^' ? 0 : 1), depth + 1);
                left = token switch
                {
                    '+' => left + right,
                    '-' => left - right,
                    '*' => left * right,
                    '/' => left / right,
                    '%' => left % right,
                    '^' => Power(left, right),
                    _ => throw new FormatException()
                };
            }
        }

        private static decimal Power(decimal value, decimal exponent)
        {
            if (decimal.Truncate(exponent) != exponent || Math.Abs(exponent) > 12) throw new FormatException();
            var result = 1m;
            for (var i = 0; i < Math.Abs((int)exponent); i++) result *= value;
            return exponent < 0 ? 1m / result : result;
        }

        private decimal ReadNumber()
        {
            var start = _offset;
            var hasDot = false;
            while (_offset < text.Length)
            {
                var character = text[_offset];
                if (character == '.' && !hasDot) hasDot = true;
                else if (!char.IsAsciiDigit(character)) break;
                _offset++;
            }
            if (decimal.TryParse(text[start.._offset], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var result))
                return result;
            throw new FormatException();
        }

        private char Peek() => _offset < text.Length ? text[_offset] : '\0';
        private void SkipWhiteSpace()
        {
            while (_offset < text.Length && char.IsWhiteSpace(text[_offset])) _offset++;
        }
    }
}
