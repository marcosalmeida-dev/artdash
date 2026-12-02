namespace ArtDash.Shared.Documents;

/// <summary>
/// Inscrição Estadual (IE): the state tax registration of a Brazilian company. Each state (UF) has its own
/// length and check digits (Sintegra rules); a company that is not an ICMS taxpayer is "ISENTO". Shared by the
/// server (validation) and the client (input mask), so both read the number the same way.
/// </summary>
public static class StateRegistration
{
    public const string Exempt = "ISENTO";

    /// <summary>The longest IE (PE in the old format, RO): 14 digits.</summary>
    public const int MaxDigits = 14;

    /// <summary>Mask (MudBlazor <c>PatternMask</c>, 0 = digit) when the state is not known yet.</summary>
    public const string DefaultMask = "00000000000000";

    /// <summary>
    /// The input mask of each state's current format. States where two lengths are valid (BA 8 or 9 digits,
    /// RN 9 or 10, TO 9 or 11) take digits only, because a fixed mask would misplace the separators of the other.
    /// </summary>
    private static readonly Dictionary<string, string> Masks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AC"] = "00.000.000/000-00",
        ["AL"] = "000000000",
        ["AP"] = "000000000",
        ["AM"] = "00.000.000-0",
        ["BA"] = "000000000",
        ["CE"] = "00000000-0",
        ["DF"] = "00000000000-00",
        ["ES"] = "000.000.00-0",
        ["GO"] = "00.000.000-0",
        ["MA"] = "000000000",
        ["MT"] = "0000000000-0",
        ["MS"] = "00.000.000-0",
        ["MG"] = "000.000.000/0000",
        ["PA"] = "00-000000-0",
        ["PB"] = "00000000-0",
        ["PR"] = "00000000-00",
        ["PE"] = "0000000-00",
        ["PI"] = "000000000",
        ["RJ"] = "00.000.00-0",
        ["RN"] = "0000000000",
        ["RS"] = "000/0000000",
        ["RO"] = "0000000000000-0",
        ["RR"] = "00000000-0",
        ["SC"] = "000.000.000",
        ["SP"] = "000.000.000.000",
        ["SE"] = "00000000-0",
        ["TO"] = "00000000000"
    };

    private static readonly Dictionary<string, Func<int[], bool>> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AC"] = n => n.Length == 13 && TwoDigitsLikeDf(n),
        ["AL"] = n => n.Length == 9 && n[8] == TimesTenMod11(Sum(n, 9, 8, 7, 6, 5, 4, 3, 2)),
        ["AP"] = Amapa,
        ["AM"] = Amazonas,
        ["BA"] = Bahia,
        ["CE"] = Standard9,
        ["DF"] = n => n.Length == 13 && TwoDigitsLikeDf(n),
        ["ES"] = Standard9,
        ["GO"] = Goias,
        ["MA"] = Standard9,
        ["MT"] = MatoGrosso,
        ["MS"] = Standard9,
        ["MG"] = MinasGerais,
        ["PA"] = Standard9,
        ["PB"] = Standard9,
        ["PR"] = n => n.Length == 10
                      && n[8] == Mod11(Sum(n, 3, 2, 7, 6, 5, 4, 3, 2))
                      && n[9] == Mod11(Sum(n, 4, 3, 2, 7, 6, 5, 4, 3, 2)),
        ["PE"] = Pernambuco,
        ["PI"] = Standard9,
        ["RJ"] = n => n.Length == 8 && n[7] == Mod11(Sum(n, 2, 7, 6, 5, 4, 3, 2)),
        ["RN"] = RioGrandeDoNorte,
        ["RS"] = n => n.Length == 10 && n[9] == Mod11(Sum(n, 2, 9, 8, 7, 6, 5, 4, 3, 2)),
        ["RO"] = Rondonia,
        ["RR"] = Roraima,
        ["SC"] = Standard9,
        ["SP"] = SaoPaulo,
        ["SE"] = Standard9,
        ["TO"] = Tocantins
    };

    /// <summary>Whether <paramref name="state"/> is a Brazilian UF.</summary>
    public static bool IsKnownState(string? state) => state is not null && Rules.ContainsKey(state.Trim());

    /// <summary>The input mask for the state's IE (digits only, up to 14, when the state is unknown).</summary>
    public static string MaskFor(string? state) =>
        state is not null && Masks.TryGetValue(state.Trim(), out var mask) ? mask : DefaultMask;

    /// <summary>
    /// The IE laid out with the state's mask ("110042490114" in SP → "110.042.490.114"); "ISENTO" as is; digits
    /// only when they do not fit the mask (another state's number, or a legacy length).
    /// </summary>
    public static string Format(string? value, string? state)
    {
        var normalized = Normalize(value);
        if (normalized is null or Exempt)
        {
            return normalized ?? string.Empty;
        }

        var mask = MaskFor(state);
        if (normalized.Length > mask.Count(c => c == '0'))
        {
            return normalized;
        }

        var result = new System.Text.StringBuilder(mask.Length);
        var next = 0;
        foreach (var c in mask)
        {
            if (next == normalized.Length)
            {
                break;
            }

            result.Append(c == '0' ? normalized[next++] : c);
        }

        return result.ToString();
    }

    public static bool IsExempt(string? value) =>
        string.Equals(value?.Trim(), Exempt, StringComparison.OrdinalIgnoreCase);

    /// <summary>How it is stored: digits only, <see cref="Exempt"/>, or null when blank.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (IsExempt(value))
        {
            return Exempt;
        }

        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        return digits.Length == 0 ? null : digits;
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a valid IE of <paramref name="state"/> (separators allowed) or
    /// "ISENTO". Blank is valid: the field is optional.
    /// </summary>
    public static bool IsValid(string? value, string? state)
    {
        if (string.IsNullOrWhiteSpace(value) || IsExempt(value))
        {
            return true;
        }

        if (value.Any(c => !char.IsAsciiDigit(c) && c is not ('.' or '-' or '/' or ' ')))
        {
            return false;
        }

        var digits = value.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        return digits.Length is > 0 and <= MaxDigits
               && state is not null
               && Rules.TryGetValue(state.Trim(), out var rule)
               && rule(digits);
    }

    // ------------------------------------------------------------ Check digit helpers

    /// <summary>Σ digit × weight, over as many digits as there are weights.</summary>
    private static int Sum(IReadOnlyList<int> digits, params int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            sum += digits[i] * weights[i];
        }

        return sum;
    }

    /// <summary>The usual modulo 11: remainder 0 or 1 gives 0, otherwise 11 − remainder.</summary>
    private static int Mod11(int sum)
    {
        var remainder = sum % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    /// <summary>(sum × 10) mod 11, 10 becoming 0 (AL, RN).</summary>
    private static int TimesTenMod11(int sum)
    {
        var digit = sum * 10 % 11;
        return digit == 10 ? 0 : digit;
    }

    /// <summary>11 − (sum mod 11), minus 10 when it has two digits (RO, PE in the old format).</summary>
    private static int ElevenMinusWrapped(int sum)
    {
        var digit = 11 - (sum % 11);
        return digit >= 10 ? digit - 10 : digit;
    }

    private static int Number(IReadOnlyList<int> digits, int count)
    {
        var number = 0;
        for (var i = 0; i < count; i++)
        {
            number = number * 10 + digits[i];
        }

        return number;
    }

    // ------------------------------------------------------------ States

    /// <summary>9 digits, one modulo 11 check digit with weights 9..2 (CE, ES, MA, MS, PA, PB, PI, SC, SE, TO).</summary>
    private static bool Standard9(int[] n) => n.Length == 9 && n[8] == Mod11(Sum(n, 9, 8, 7, 6, 5, 4, 3, 2));

    /// <summary>13 digits, two modulo 11 check digits (AC, DF).</summary>
    private static bool TwoDigitsLikeDf(int[] n) =>
        n[11] == Mod11(Sum(n, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2))
        && n[12] == Mod11(Sum(n, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2));

    private static bool Amapa(int[] n)
    {
        if (n.Length != 9 || n[0] != 0 || n[1] != 3)
        {
            return false;
        }

        var number = Number(n, 8);
        var (p, d) = number switch
        {
            >= 3_000_001 and <= 3_017_000 => (5, 0),
            >= 3_017_001 and <= 3_019_022 => (9, 1),
            _ => (0, 0)
        };

        var digit = 11 - ((p + Sum(n, 9, 8, 7, 6, 5, 4, 3, 2)) % 11);
        digit = digit switch
        {
            10 => 0,
            11 => d,
            _ => digit
        };

        return n[8] == digit;
    }

    private static bool Amazonas(int[] n)
    {
        if (n.Length != 9)
        {
            return false;
        }

        var sum = Sum(n, 9, 8, 7, 6, 5, 4, 3, 2);
        var digit = sum < 11 ? 11 - sum : Mod11(sum);
        return n[8] == digit % 10;
    }

    /// <summary>
    /// 8 or 9 digits, the last two being check digits computed last-first; modulo 10 or 11 depending on the
    /// first (8 digits) or second (9 digits) digit.
    /// </summary>
    private static bool Bahia(int[] n)
    {
        if (n.Length is not (8 or 9))
        {
            return false;
        }

        var baseLength = n.Length - 2;
        var useMod10 = (n.Length == 8 ? n[0] : n[1]) is 0 or 1 or 2 or 3 or 4 or 5 or 8;
        int Check(int sum) => useMod10 ? (10 - (sum % 10)) % 10 : Mod11(sum);

        var second = 0;
        for (var i = 0; i < baseLength; i++)
        {
            second += n[i] * (baseLength + 1 - i);
        }

        second = Check(second);

        var first = second * 2;
        for (var i = 0; i < baseLength; i++)
        {
            first += n[i] * (baseLength + 2 - i);
        }

        first = Check(first);

        return n[baseLength] == first && n[baseLength + 1] == second;
    }

    private static bool Goias(int[] n)
    {
        if (n.Length != 9)
        {
            return false;
        }

        var number = Number(n, 8);
        if (number == 11_094_402)
        {
            return n[8] is 0 or 1;
        }

        var remainder = Sum(n, 9, 8, 7, 6, 5, 4, 3, 2) % 11;
        var digit = remainder switch
        {
            0 => 0,
            1 => number is >= 10_103_105 and <= 10_119_997 ? 1 : 0,
            _ => 11 - remainder
        };

        return n[8] == digit;
    }

    /// <summary>11 digits (shorter numbers are zero-padded on the left).</summary>
    private static bool MatoGrosso(int[] n)
    {
        if (n.Length is < 9 or > 11)
        {
            return false;
        }

        var padded = new int[11 - n.Length].Concat(n).ToArray();
        return padded[10] == Mod11(Sum(padded, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2));
    }

    /// <summary>
    /// 13 digits. First check digit: a 0 inserted after the municipality code, weights 1,2 alternating, digits of
    /// each product summed, distance to the next ten. Second: modulo 11.
    /// </summary>
    private static bool MinasGerais(int[] n)
    {
        if (n.Length != 13)
        {
            return false;
        }

        int[] expanded = [n[0], n[1], n[2], 0, .. n[3..11]];
        var sum = 0;
        for (var i = 0; i < expanded.Length; i++)
        {
            var product = expanded[i] * (i % 2 == 0 ? 1 : 2);
            sum += product / 10 + product % 10;
        }

        var first = (10 - (sum % 10)) % 10;
        int[] withFirst = [.. n[..11], first];
        var second = Mod11(Sum(withFirst, 3, 2, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2));

        return n[11] == first && n[12] == second;
    }

    /// <summary>9 digits (e-Fisco, two check digits) or the old 14-digit format.</summary>
    private static bool Pernambuco(int[] n) => n.Length switch
    {
        9 => n[7] == Mod11(Sum(n, 8, 7, 6, 5, 4, 3, 2)) && n[8] == Mod11(Sum(n, 9, 8, 7, 6, 5, 4, 3, 2)),
        14 => n[13] == ElevenMinusWrapped(Sum(n, 5, 4, 3, 2, 1, 9, 8, 7, 6, 5, 4, 3, 2)),
        _ => false
    };

    private static bool RioGrandeDoNorte(int[] n) => n.Length switch
    {
        9 => n[8] == TimesTenMod11(Sum(n, 9, 8, 7, 6, 5, 4, 3, 2)),
        10 => n[9] == TimesTenMod11(Sum(n, 10, 9, 8, 7, 6, 5, 4, 3, 2)),
        _ => false
    };

    /// <summary>14 digits; the old 9-digit format ignores the 3-digit municipality code.</summary>
    private static bool Rondonia(int[] n) => n.Length switch
    {
        14 => n[13] == ElevenMinusWrapped(Sum(n, 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2)),
        9 => n[8] == ElevenMinusWrapped(Sum(n[3..], 6, 5, 4, 3, 2)),
        _ => false
    };

    /// <summary>9 digits, weights 1..8, modulo 9.</summary>
    private static bool Roraima(int[] n) => n.Length == 9 && n[8] == Sum(n, 1, 2, 3, 4, 5, 6, 7, 8) % 9;

    /// <summary>12 digits (industry and commerce), check digits at positions 9 and 12 (last digit of mod 11).</summary>
    private static bool SaoPaulo(int[] n) =>
        n.Length == 12
        && n[8] == Sum(n, 1, 3, 4, 5, 6, 7, 8, 10) % 11 % 10
        && n[11] == Sum(n, 3, 2, 10, 9, 8, 7, 6, 5, 4, 3, 2) % 11 % 10;

    /// <summary>9 digits, or the old 11-digit format whose 3rd–4th digits (category 01, 02, 03 or 99) are skipped.</summary>
    private static bool Tocantins(int[] n)
    {
        if (n.Length == 9)
        {
            return Standard9(n);
        }

        if (n.Length != 11 || (n[2] * 10 + n[3]) is not (1 or 2 or 3 or 99))
        {
            return false;
        }

        int[] reduced = [n[0], n[1], .. n[4..]];
        return Standard9(reduced);
    }
}
