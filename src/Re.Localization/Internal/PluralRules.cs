using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Re.Localization;

/// <summary>Vendored CLDR plural locale row: rule conditions for the zero, one, two, few and many
/// categories; the other category is always the final fallback.</summary>
internal readonly struct CldrPluralLocaleData(
    string locale,
    string? zero,
    string? one,
    string? two,
    string? few,
    string? many)
{
    internal string Locale { get; } = locale;

    internal string? Zero { get; } = zero;

    internal string? One { get; } = one;

    internal string? Two { get; } = two;

    internal string? Few { get; } = few;

    internal string? Many { get; } = many;
}

/// <summary>Selects CLDR cardinal and ordinal plural categories for every locale present in the
/// vendored CLDR 49.0.0 data (225 cardinal and 109 ordinal locales). Locale matching uses
/// deterministic parent-tag fallback (for example <c>pt-BR</c> uses <c>pt</c>, while
/// <c>pt-PT</c> uses its exact rule). Locales without a bundled rule return <c>false</c> so the
/// caller can fall back safely to <c>other</c> and report a diagnostic instead of silently
/// applying English rules. Trailing decimal zeros are visible fraction digits (<c>v</c>, <c>f</c>);
/// compact decimal exponents are not represented (<c>c = 0</c>, <c>e = 0</c>).</summary>
internal static class PluralRules
{
    private static readonly decimal[] PowersOfTen = CreatePowersOfTen();
    private static readonly Dictionary<string, CompiledRuleSet> CardinalRules = Build(PluralRuleData.Cardinal);
    private static readonly Dictionary<string, CompiledRuleSet> OrdinalRules = Build(PluralRuleData.Ordinal);

    internal static bool TrySelect(
        string? localeTag,
        decimal number,
        bool ordinal,
        out string category)
    {
        var rules = ordinal ? OrdinalRules : CardinalRules;
        if (!TryFindRuleSet(rules, localeTag, out var ruleSet))
        {
            category = "other";
            return false;
        }

        category = ruleSet.Select(new PluralOperands(number));
        return true;
    }

    private static bool TryFindRuleSet(
        Dictionary<string, CompiledRuleSet> rules,
        string? localeTag,
        [NotNullWhen(true)] out CompiledRuleSet? ruleSet)
    {
        foreach (var candidate in CldrLocaleTag.GetCandidates(localeTag))
        {
            if (rules.TryGetValue(candidate, out ruleSet))
            {
                return true;
            }
        }

        ruleSet = null;
        return false;
    }

    private static Dictionary<string, CompiledRuleSet> Build(CldrPluralLocaleData[] data)
    {
        var result = new Dictionary<string, CompiledRuleSet>(data.Length, StringComparer.Ordinal);
        foreach (var entry in data)
        {
            result.Add(entry.Locale, new CompiledRuleSet(entry));
        }

        return result;
    }

    private static decimal[] CreatePowersOfTen()
    {
        var powers = new decimal[29];
        var value = 1m;
        for (var index = 0; index < powers.Length; index++)
        {
            powers[index] = value;
            if (index + 1 < powers.Length)
            {
                value *= 10m;
            }
        }

        return powers;
    }

    private sealed class CompiledRuleSet
    {
        private readonly CategoryRule[] _rules;

        internal CompiledRuleSet(CldrPluralLocaleData data)
        {
            var rules = new List<CategoryRule>(5);
            Add("zero", data.Zero);
            Add("one", data.One);
            Add("two", data.Two);
            Add("few", data.Few);
            Add("many", data.Many);
            _rules = rules.ToArray();

            void Add(string category, string? condition)
            {
                if (condition is not null)
                {
                    rules.Add(new CategoryRule(category, RuleParser.Parse(condition)));
                }
            }
        }

        internal string Select(in PluralOperands operands)
        {
            foreach (var rule in _rules)
            {
                if (rule.Condition.Matches(operands))
                {
                    return rule.Category;
                }
            }

            return "other";
        }
    }

    private sealed class CategoryRule(string category, PluralCondition condition)
    {
        internal string Category { get; } = category;

        internal PluralCondition Condition { get; } = condition;
    }

    private sealed class PluralCondition(PluralConjunction[] alternatives)
    {
        internal bool Matches(in PluralOperands operands)
        {
            foreach (var alternative in alternatives)
            {
                if (alternative.Matches(operands))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class PluralConjunction(PluralRelation[] relations)
    {
        internal bool Matches(in PluralOperands operands)
        {
            foreach (var relation in relations)
            {
                if (!relation.Matches(operands))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private sealed class PluralRelation(
        PluralOperand operand,
        decimal modulo,
        bool negated,
        PluralRange[] ranges)
    {
        internal bool Matches(in PluralOperands operands)
        {
            var value = operands.Get(operand);
            if (modulo != 0m)
            {
                value %= modulo;
            }

            var matched = false;
            foreach (var range in ranges)
            {
                if (range.Matches(value))
                {
                    matched = true;
                    break;
                }
            }

            return negated ? !matched : matched;
        }
    }

    private readonly struct PluralRange(decimal minimum, decimal maximum, bool isRange)
    {
        internal bool Matches(decimal value)
        {
            if (!isRange)
            {
                return value == minimum;
            }

            return value == decimal.Truncate(value) && value >= minimum && value <= maximum;
        }
    }

    private enum PluralOperand
    {
        N,
        I,
        V,
        W,
        F,
        T,
        C,
        E,
    }

    private static class RuleParser
    {
        internal static PluralCondition Parse(string condition)
        {
            var parser = new Parser(condition);
            return parser.Parse();
        }

        private sealed class Parser(string text)
        {
            private int _position;

            internal PluralCondition Parse()
            {
                var alternatives = new List<PluralConjunction>();
                alternatives.Add(ParseConjunction());
                while (TryConsumeKeyword("or"))
                {
                    alternatives.Add(ParseConjunction());
                }

                SkipWhitespace();
                if (_position != text.Length)
                {
                    throw Invalid($"Unexpected token at position {_position} in plural rule '{text}'.");
                }

                return new PluralCondition([.. alternatives]);
            }

            private PluralConjunction ParseConjunction()
            {
                var relations = new List<PluralRelation>();
                relations.Add(ParseRelation());
                while (TryConsumeKeyword("and"))
                {
                    relations.Add(ParseRelation());
                }

                return new PluralConjunction([.. relations]);
            }

            private PluralRelation ParseRelation()
            {
                SkipWhitespace();
                var operand = ParseOperand();
                SkipWhitespace();

                var modulo = 0m;
                if (Peek() == '%')
                {
                    _position++;
                    SkipWhitespace();
                    modulo = ParseNumber();
                    if (modulo <= 0m)
                    {
                        throw Invalid($"Modulo must be positive in plural rule '{text}'.");
                    }
                }

                SkipWhitespace();
                bool negated;
                if (Peek() == '!' && Peek(1) == '=')
                {
                    _position += 2;
                    negated = true;
                }
                else if (Peek() == '=')
                {
                    _position++;
                    negated = false;
                }
                else
                {
                    throw Invalid($"Expected '=' or '!=' in plural rule '{text}'.");
                }

                var ranges = new List<PluralRange>();
                while (true)
                {
                    SkipWhitespace();
                    var minimum = ParseNumber();
                    SkipWhitespace();
                    var isRange = false;
                    var maximum = minimum;
                    if (Peek() == '.' && Peek(1) == '.')
                    {
                        _position += 2;
                        SkipWhitespace();
                        maximum = ParseNumber();
                        if (maximum < minimum)
                        {
                            throw Invalid($"Descending range in plural rule '{text}'.");
                        }

                        isRange = true;
                    }

                    ranges.Add(new PluralRange(minimum, maximum, isRange));
                    SkipWhitespace();
                    if (Peek() != ',')
                    {
                        break;
                    }

                    _position++;
                }

                return new PluralRelation(operand, modulo, negated, [.. ranges]);
            }

            private PluralOperand ParseOperand()
            {
                var character = Peek();
                _position++;
                return character switch
                {
                    'n' => PluralOperand.N,
                    'i' => PluralOperand.I,
                    'v' => PluralOperand.V,
                    'w' => PluralOperand.W,
                    'f' => PluralOperand.F,
                    't' => PluralOperand.T,
                    'c' => PluralOperand.C,
                    'e' => PluralOperand.E,
                    _ => throw Invalid($"Unknown plural operand '{character}' in plural rule '{text}'."),
                };
            }

            private decimal ParseNumber()
            {
                SkipWhitespace();
                var start = _position;
                while (char.IsAsciiDigit(Peek()))
                {
                    _position++;
                }

                if (_position > start
                    && Peek() == '.'
                    && char.IsAsciiDigit(Peek(1)))
                {
                    _position++;
                    while (char.IsAsciiDigit(Peek()))
                    {
                        _position++;
                    }
                }

                if (_position == start)
                {
                    throw Invalid($"Expected a number at position {_position} in plural rule '{text}'.");
                }

                return decimal.Parse(
                    text.AsSpan(start, _position - start),
                    NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture);
            }

            private bool TryConsumeKeyword(string keyword)
            {
                SkipWhitespace();
                if (_position + keyword.Length > text.Length)
                {
                    return false;
                }

                if (!text.AsSpan(_position, keyword.Length).SequenceEqual(keyword.AsSpan()))
                {
                    return false;
                }

                var next = _position + keyword.Length;
                if (next < text.Length && char.IsAsciiLetter(text[next]))
                {
                    return false;
                }

                _position = next;
                return true;
            }

            private void SkipWhitespace()
            {
                while (_position < text.Length && text[_position] is ' ' or '\t' or '\n' or '\r')
                {
                    _position++;
                }
            }

            private char Peek(int offset = 0)
            {
                var index = _position + offset;
                return index < text.Length ? text[index] : '\0';
            }

            private static FormatException Invalid(string message) => new(message);
        }
    }

    private readonly struct PluralOperands
    {
        internal PluralOperands(decimal number)
        {
            Span<int> bits = stackalloc int[4];
            decimal.GetBits(number, bits);
            var scale = (bits[3] >> 16) & 0x7F;
            var magnitude = new decimal(bits[0], bits[1], bits[2], isNegative: false, scale: 0);
            N = new decimal(bits[0], bits[1], bits[2], isNegative: false, (byte)scale);
            I = decimal.Truncate(N);
            V = scale;
            if (scale == 0)
            {
                F = 0m;
                W = 0;
                T = 0m;
            }
            else
            {
                var divisor = PowersOfTen[scale];
                F = magnitude % divisor;
                if (F == 0m)
                {
                    W = 0;
                    T = 0m;
                }
                else
                {
                    var trimmed = F;
                    var digits = scale;
                    while (digits > 0 && trimmed % 10m == 0m)
                    {
                        trimmed /= 10m;
                        digits--;
                    }

                    W = digits;
                    T = trimmed;
                }
            }
        }

        internal decimal N { get; }

        internal decimal I { get; }

        internal int V { get; }

        internal int W { get; }

        internal decimal F { get; }

        internal decimal T { get; }

        internal decimal Get(PluralOperand operand) => operand switch
        {
            PluralOperand.N => N,
            PluralOperand.I => I,
            PluralOperand.V => V,
            PluralOperand.W => W,
            PluralOperand.F => F,
            PluralOperand.T => T,
            PluralOperand.C => 0m,
            PluralOperand.E => 0m,
            _ => 0m,
        };
    }
}
