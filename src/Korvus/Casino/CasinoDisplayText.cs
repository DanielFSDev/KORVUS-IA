using System.Text.RegularExpressions;

namespace Korvus.Casino
{
    // Somente exibição: as chaves internas e o CSV continuam sem acento.
    internal static partial class CasinoDisplayText
    {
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
