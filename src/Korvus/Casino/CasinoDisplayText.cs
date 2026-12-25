using System.Globalization;
using System.Text.RegularExpressions;

namespace Korvus.Casino
{
    // Somente exibição: as chaves internas e o CSV continuam sem acento.
    internal static partial class CasinoDisplayText
    {
        private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

        private static readonly (string From, string To)[] Words =
        {
            ("Duzias", "Dúzias"), ("Duzia", "Dúzia"), ("duzias", "dúzias"), ("duzia", "dúzia"),
            ("Numeros", "Números"), ("numeros", "números"), ("Aleatorios", "Aleatórios"), ("Aleatoria", "Aleatória"),
            ("Dinamicos", "Dinâmicos"), ("Reversao", "Reversão"), ("pos-4", "pós-4"), ("Empirica", "Empírica"),
            ("Impar", "Ímpar"), ("impar", "ímpar")
        };

        [GeneratedRegex(@"\b([123])a\b")]
        private static partial Regex OrdinalRegex();

        [GeneratedRegex(@"(\d)g\)")]
        private static partial Regex SpinCountRegex();

        public static string Pretty(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            foreach (var (from, to) in Words)
                text = text.Replace(from, to, StringComparison.Ordinal);
            return SpinCountRegex().Replace(OrdinalRegex().Replace(text, "$1ª"), "$1 giros)");
        }

        public static string DescribeSpin(RouletteSpinRow spin) =>
            spin.Number == 0 ? "Zero" : $"{Pretty(spin.Parity)}, {Pretty(spin.Dozen)} dúzia";

        public static string FormatChipLabel(int chipValue) => CasinoSettings.NormalizeSimulationChipValue(chipValue) switch
        {
            100_000 => "100k",
            50_000 => "50k",
            25_000 => "25k",
            5_000 => "5k",
            _ => "1k"
        };

        public static long ComputeChipMoney(int units, int chipValue) =>
            (long)units * CasinoSettings.NormalizeSimulationChipValue(chipValue);

        public static long ScalePaperBase1kProfit(int profitBase1k, int chipValue) =>
            (long)profitBase1k * (CasinoSettings.NormalizeSimulationChipValue(chipValue) / 1_000);

        public static string FormatMoneyCompact(long amount, bool signed = true)
        {
            if (amount == 0)
                return "$0";

            string sign = amount < 0 ? "-" : (signed ? "+" : string.Empty);
            long abs = Math.Abs(amount);

            if (abs >= 1_000_000)
            {
                if (abs % 1_000_000 == 0)
                    return $"{sign}${(abs / 1_000_000).ToString("N0", PtBr)}M";

                double millions = abs / 1_000_000.0;
                return $"{sign}${millions.ToString("0.##", PtBr)}M";
            }

            if (abs >= 1_000)
            {
                if (abs % 1_000 == 0)
                    return $"{sign}${(abs / 1_000).ToString("N0", PtBr)}k";

                double thousands = abs / 1_000.0;
                return $"{sign}${thousands.ToString("0.##", PtBr)}k";
            }

            return $"{sign}${abs.ToString("N0", PtBr)}";
        }

        public static string FormatMoneyExact(long amount, bool signed = true)
        {
            if (amount == 0)
                return "$0";

            string sign = amount < 0 ? "-" : (signed ? "+" : string.Empty);
            return $"{sign}${Math.Abs(amount).ToString("N0", PtBr)}";
        }

        public static string FormatChipMoney(int units, int chipValue, bool signed = true) =>
            FormatMoneyCompact(ComputeChipMoney(units, chipValue), signed);

        public static string FormatChipMoneyExact(int units, int chipValue, bool signed = true) =>
            FormatMoneyExact(ComputeChipMoney(units, chipValue), signed);

        // Tira o prefixo repetido ("ATIVO (...) — ", "SIMULAÇÃO • ") porque o cartão já diz o modo.
        public static string ShortStatus(string? status)
        {
            if (string.IsNullOrWhiteSpace(status)) return string.Empty;
            string s = status.Trim();
            int dash = s.IndexOf(" — ", StringComparison.Ordinal);
            if (dash >= 0 && (s.StartsWith("ATIVO", StringComparison.Ordinal) || s.StartsWith("Armado", StringComparison.Ordinal)))
                s = s[(dash + 3)..];
            else if (s.StartsWith("SIMULAÇÃO • ", StringComparison.Ordinal))
                s = s["SIMULAÇÃO • ".Length..].Replace(" (sem cliques)", string.Empty, StringComparison.Ordinal);
            s = s.Replace("1 alvo(s)", "1 casa", StringComparison.Ordinal).Replace("alvo(s)", "casas", StringComparison.Ordinal);
            return s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
        }
    }
}
