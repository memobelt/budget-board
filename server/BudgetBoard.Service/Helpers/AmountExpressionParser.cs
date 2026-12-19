using System.Globalization;

namespace BudgetBoard.Service.Helpers;

/// <summary>
/// Why a formula was rejected, so the user can be shown a specific message.
/// </summary>
internal enum AmountExpressionError
{
    Invalid,
    DivisionByZero,
    Overflow,
}

internal sealed class AmountExpressionException(AmountExpressionError error) : Exception
{
    internal AmountExpressionError Error { get; } = error;
}

/// <summary>
/// A parsed formula such as "amount * -1". Parse it once, then evaluate it for each transaction.
/// </summary>
internal sealed class AmountExpression
{
    private readonly AmountExpressionParser.Node root;

    internal AmountExpression(AmountExpressionParser.Node root)
    {
        this.root = root;
    }

    internal decimal Evaluate(decimal amount)
    {
        return root.Evaluate(amount);
    }
}

/// <summary>
/// Parses the formula of an automatic rule's "set amount" action, e.g. "(amount + 5) * 2", into a
/// tree of nodes that can be evaluated.
///
/// This is a recursive descent parser: each method handles one level of precedence and calls the
/// next one for anything that binds tighter. From loosest to tightest:
/// ParseExpression (+ -), ParseTerm (* /), ParseUnary (a leading sign), and ParsePrimary (a number,
/// "amount" or parentheses).
/// </summary>
internal static class AmountExpressionParser
{
    // Nested parentheses mean nested method calls, so limit how much a user can enter.
    private const int MaximumExpressionLength = 256;
    private const int MaximumTokenCount = 128;

    internal static AmountExpression Parse(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > MaximumExpressionLength)
        {
            throw new AmountExpressionException(AmountExpressionError.Invalid);
        }

        try
        {
            var parser = new Parser(expression);
            return new AmountExpression(parser.Parse());
        }
        catch (AmountExpressionException)
        {
            throw;
        }
        catch (OverflowException)
        {
            throw new AmountExpressionException(AmountExpressionError.Overflow);
        }
    }

    /// <summary>
    /// One part of the formula: a number, "amount", or an operation on other nodes.
    /// </summary>
    internal abstract class Node
    {
        internal abstract decimal Evaluate(decimal amount);

        /// <summary>
        /// Gets the node's value if it doesn't use "amount", so it's the same for every
        /// transaction.
        /// </summary>
        internal abstract bool TryGetConstant(out decimal value);
    }

    private enum BinaryOperation
    {
        Add,
        Subtract,
        Multiply,
        Divide,
    }

    private sealed class Parser(string expression)
    {
        private readonly string expression = expression;
        private int position;
        private int tokenCount;

        internal Node Parse()
        {
            var result = ParseExpression();
            SkipWhitespace();
            // Anything left over means this isn't one complete formula, e.g. "amount 5".
            if (position != expression.Length)
            {
                throw new AmountExpressionException(AmountExpressionError.Invalid);
            }

            return result;
        }

        private Node ParseExpression()
        {
            var result = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                // Adding to "result" from left to right makes "10 - 4 - 3" mean "(10 - 4) - 3".
                if (!TryConsume('+') && !TryConsume('-'))
                {
                    return result;
                }

                // TryConsume has already moved past the operator, so look one character back.
                var operation =
                    expression[position - 1] == '+'
                        ? BinaryOperation.Add
                        : BinaryOperation.Subtract;
                var right = ParseTerm();
                result = new BinaryNode(operation, result, right);
            }
        }

        private Node ParseTerm()
        {
            var result = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (!TryConsume('*') && !TryConsume('/'))
                {
                    return result;
                }

                var operation =
                    expression[position - 1] == '*'
                        ? BinaryOperation.Multiply
                        : BinaryOperation.Divide;
                var right = ParseUnary();
                result = new BinaryNode(operation, result, right);
            }
        }

        private Node ParseUnary()
        {
            SkipWhitespace();
            if (TryConsume('+') || TryConsume('-'))
            {
                return new UnaryNode(expression[position - 1], ParseUnary());
            }

            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            SkipWhitespace();
            if (TryConsume('('))
            {
                var result = ParseExpression();
                SkipWhitespace();
                if (!TryConsume(')'))
                {
                    throw new AmountExpressionException(AmountExpressionError.Invalid);
                }

                return result;
            }

            if (position < expression.Length && IsAsciiDigit(expression[position]))
            {
                return ParseNumber();
            }

            if (position < expression.Length && IsIdentifierStart(expression[position]))
            {
                return ParseIdentifier();
            }

            throw new AmountExpressionException(AmountExpressionError.Invalid);
        }

        private Node ParseNumber()
        {
            var start = position;
            while (position < expression.Length && IsAsciiDigit(expression[position]))
            {
                position++;
            }

            if (position < expression.Length && expression[position] == '.')
            {
                position++;
                while (position < expression.Length && IsAsciiDigit(expression[position]))
                {
                    position++;
                }
            }

            var literal = expression[start..position];
            // Only digits and a dot get this far, so this fails only when the number is too large.
            if (
                !decimal.TryParse(
                    literal,
                    NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out var value
                )
            )
            {
                throw new AmountExpressionException(AmountExpressionError.Overflow);
            }

            CountToken();
            return new LiteralNode(value);
        }

        private Node ParseIdentifier()
        {
            var start = position;
            while (
                position < expression.Length
                && (IsIdentifierStart(expression[position]) || IsAsciiDigit(expression[position]))
            )
            {
                position++;
            }

            var identifier = expression[start..position];
            if (!identifier.Equals("amount", StringComparison.OrdinalIgnoreCase))
            {
                throw new AmountExpressionException(AmountExpressionError.Invalid);
            }

            CountToken();
            return new AmountNode();
        }

        private bool TryConsume(char expected)
        {
            if (position >= expression.Length || expression[position] != expected)
            {
                return false;
            }

            position++;
            CountToken();
            return true;
        }

        private void SkipWhitespace()
        {
            while (position < expression.Length && char.IsWhiteSpace(expression[position]))
            {
                position++;
            }
        }

        private void CountToken()
        {
            tokenCount++;
            if (tokenCount > MaximumTokenCount)
            {
                throw new AmountExpressionException(AmountExpressionError.Invalid);
            }
        }

        private static bool IsAsciiDigit(char value)
        {
            return value is >= '0' and <= '9';
        }

        private static bool IsIdentifierStart(char value)
        {
            return value is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_';
        }
    }

    private sealed class LiteralNode(decimal value) : Node
    {
        internal override decimal Evaluate(decimal amount)
        {
            return value;
        }

        internal override bool TryGetConstant(out decimal constant)
        {
            constant = value;
            return true;
        }
    }

    private sealed class AmountNode : Node
    {
        internal override decimal Evaluate(decimal amount)
        {
            return amount;
        }

        internal override bool TryGetConstant(out decimal constant)
        {
            constant = default;
            return false;
        }
    }

    private sealed class UnaryNode(char operation, Node operand) : Node
    {
        internal override decimal Evaluate(decimal amount)
        {
            return operation == '-' ? checked(-operand.Evaluate(amount)) : operand.Evaluate(amount);
        }

        internal override bool TryGetConstant(out decimal constant)
        {
            if (!operand.TryGetConstant(out var value))
            {
                constant = default;
                return false;
            }

            constant = operation == '-' ? checked(-value) : value;
            return true;
        }
    }

    private sealed class BinaryNode : Node
    {
        private readonly BinaryOperation operation;
        private readonly Node left;
        private readonly Node right;

        internal BinaryNode(BinaryOperation operation, Node left, Node right)
        {
            this.operation = operation;
            this.left = left;
            this.right = right;

            // Catches "amount / 0" while parsing, so it's rejected when the rule is saved. Dividing
            // by something that uses "amount" can only be checked when the rule runs.
            if (
                operation == BinaryOperation.Divide
                && right.TryGetConstant(out var divisor)
                && divisor == 0
            )
            {
                throw new AmountExpressionException(AmountExpressionError.DivisionByZero);
            }
        }

        internal override decimal Evaluate(decimal amount)
        {
            var leftValue = left.Evaluate(amount);
            var rightValue = right.Evaluate(amount);
            if (operation == BinaryOperation.Add)
            {
                return checked(leftValue + rightValue);
            }
            if (operation == BinaryOperation.Subtract)
            {
                return checked(leftValue - rightValue);
            }
            if (operation == BinaryOperation.Multiply)
            {
                return checked(leftValue * rightValue);
            }
            return leftValue / rightValue;
        }

        internal override bool TryGetConstant(out decimal constant)
        {
            if (!left.TryGetConstant(out _) || !right.TryGetConstant(out _))
            {
                constant = default;
                return false;
            }

            // Neither side uses "amount", so it doesn't matter which amount is passed in.
            constant = Evaluate(0);
            return true;
        }
    }
}
