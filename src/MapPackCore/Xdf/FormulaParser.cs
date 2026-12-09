using System.Globalization;

namespace MapPackCore.Xdf;

/// <summary>Recursive-descent parser for linear TunerPro math expressions (<c>a * X + b</c>).</summary>
internal static class FormulaParser
{
    public const int MaxNesting = 32;

    private enum TokenKind
    {
        Number,
        X,
        Plus,
        Minus,
        Star,
        Slash,
        OpenParen,
        CloseParen,
    }

    private readonly record struct Token(TokenKind Kind, double Value = 0);

    private readonly record struct LinearExpr(double A, double B);

    /// <summary>Parses a linear equation in <c>X</c>; returns null and a plain-language reason if non-linear or invalid.</summary>
    public static LinearScale? TryParse(string equation, out string? error)
    {
        if (!TryLex(equation, out List<Token>? tokens, out string? lexError))
        {
            error = $"its formula \"{equation}\" has {lexError}, not understood";
            return null;
        }

        var parser = new Parser(tokens!);
        if (!parser.TryParseExpr(out LinearExpr expr, out string? parseError))
        {
            error = $"its formula \"{equation}\" is not a straight line ({parseError})";
            return null;
        }

        if (!parser.IsAtEnd)
        {
            error = $"its formula \"{equation}\" is not understood";
            return null;
        }

        if (!double.IsFinite(expr.A) || expr.A == 0.0 || !double.IsFinite(expr.B))
        {
            error = $"its formula \"{equation}\" has no usable factor";
            return null;
        }

        error = null;
        double offset = expr.B == 0.0 ? 0.0 : expr.B;
        return new LinearScale(expr.A, offset);
    }

    private static bool TryLex(string text, out List<Token>? tokens, out string? error)
    {
        var result = new List<Token>();
        int i = 0;

        while (i < text.Length)
        {
            char c = text[i];
            switch (c)
            {
                case ' ' or '\t' or '\r' or '\n':
                    i++;
                    break;
                case 'X':
                    result.Add(new Token(TokenKind.X));
                    i++;
                    break;
                case '+':
                    result.Add(new Token(TokenKind.Plus));
                    i++;
                    break;
                case '-':
                    result.Add(new Token(TokenKind.Minus));
                    i++;
                    break;
                case '*':
                    result.Add(new Token(TokenKind.Star));
                    i++;
                    break;
                case '/':
                    result.Add(new Token(TokenKind.Slash));
                    i++;
                    break;
                case '(':
                    result.Add(new Token(TokenKind.OpenParen));
                    i++;
                    break;
                case ')':
                    result.Add(new Token(TokenKind.CloseParen));
                    i++;
                    break;
                default:
                    if (char.IsAsciiDigit(c) || c == '.')
                    {
                        int start = i;
                        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.'))
                            i++;

                        if (i < text.Length && text[i] is 'e' or 'E')
                        {
                            int j = i + 1;
                            if (j < text.Length && text[j] is '+' or '-')
                                j++;

                            if (j < text.Length && char.IsAsciiDigit(text[j]))
                            {
                                i = j;
                                while (i < text.Length && char.IsAsciiDigit(text[i]))
                                    i++;
                            }
                        }

                        ReadOnlySpan<char> slice = text.AsSpan(start, i - start);
                        if (!double.TryParse(
                                slice,
                                NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                                CultureInfo.InvariantCulture,
                                out double number) ||
                            !double.IsFinite(number))
                        {
                            tokens = null;
                            error = $"number \"{slice}\"";
                            return false;
                        }

                        result.Add(new Token(TokenKind.Number, number));
                        break;
                    }

                    tokens = null;
                    error = $"\"{c}\"";
                    return false;
            }
        }

        tokens = result;
        error = null;
        return true;
    }

    private struct Parser(List<Token> tokens)
    {
        private int _at;
        private int _depth;

        public readonly bool IsAtEnd => _at >= tokens.Count;

        private readonly Token? Peek() => _at < tokens.Count ? tokens[_at] : null;

        private Token? Next() => _at < tokens.Count ? tokens[_at++] : null;

        public bool TryParseExpr(out LinearExpr value, out string? error)
        {
            if (!TryParseTerm(out value, out error))
                return false;

            while (Peek() is { } tok && tok.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                Next();
                if (!TryParseTerm(out LinearExpr right, out error))
                    return false;

                value = tok.Kind == TokenKind.Plus
                    ? new LinearExpr(value.A + right.A, value.B + right.B)
                    : new LinearExpr(value.A - right.A, value.B - right.B);
            }

            error = null;
            return true;
        }

        private bool TryParseTerm(out LinearExpr value, out string? error)
        {
            if (!TryParseFactor(out value, out error))
                return false;

            while (Peek() is { } tok && tok.Kind is TokenKind.Star or TokenKind.Slash)
            {
                Next();
                if (!TryParseFactor(out LinearExpr right, out error))
                    return false;

                if (tok.Kind == TokenKind.Star)
                {
                    if (value.A == 0.0)
                    {
                        value = new LinearExpr(value.B * right.A, value.B * right.B);
                    }
                    else if (right.A == 0.0)
                    {
                        value = new LinearExpr(value.A * right.B, value.B * right.B);
                    }
                    else
                    {
                        value = default;
                        error = "X times X";
                        return false;
                    }
                }
                else
                {
                    if (right.A != 0.0 || right.B == 0.0)
                    {
                        value = default;
                        error = "a division by X or by 0";
                        return false;
                    }

                    value = new LinearExpr(value.A / right.B, value.B / right.B);
                }
            }

            error = null;
            return true;
        }

        private bool TryParseFactor(out LinearExpr value, out string? error)
        {
            Token? tok = Next();
            if (tok is null)
            {
                value = default;
                error = "an operator without a value";
                return false;
            }

            switch (tok.Value.Kind)
            {
                case TokenKind.Number:
                    value = new LinearExpr(0.0, tok.Value.Value);
                    error = null;
                    return true;

                case TokenKind.X:
                    value = new LinearExpr(1.0, 0.0);
                    error = null;
                    return true;

                case TokenKind.Minus:
                case TokenKind.Plus:
                    if (_depth >= MaxNesting)
                    {
                        value = default;
                        error = $"more than {MaxNesting} brackets or signs inside each other";
                        return false;
                    }

                    _depth++;
                    bool signOk = TryParseFactor(out LinearExpr inner, out error);
                    _depth--;
                    if (!signOk)
                    {
                        value = default;
                        return false;
                    }

                    value = tok.Value.Kind == TokenKind.Minus
                        ? new LinearExpr(-inner.A, -inner.B)
                        : inner;
                    return true;

                case TokenKind.OpenParen:
                    if (_depth >= MaxNesting)
                    {
                        value = default;
                        error = $"more than {MaxNesting} brackets or signs inside each other";
                        return false;
                    }

                    _depth++;
                    bool exprOk = TryParseExpr(out value, out error);
                    _depth--;
                    if (!exprOk)
                        return false;

                    if (Next()?.Kind != TokenKind.CloseParen)
                    {
                        value = default;
                        error = "a bracket not closed";
                        return false;
                    }

                    error = null;
                    return true;

                default:
                    value = default;
                    error = "an operator without a value";
                    return false;
            }
        }
    }
}
