using Korvus.Casino;
using Xunit;

namespace Korvus.Tests
{
    public class CasinoDisplayTextTests
    {
        [Theory]
        [InlineData("2 Duzias", "2 Dúzias")]
        [InlineData("Preto + 3a Col 26n", "Preto + 3ª Col 26n")]
        [InlineData("Gatilho Reversao pos-4 iguais", "Gatilho Reversão pós-4 iguais")]
        [InlineData("Impar", "Ímpar")]
        [InlineData("Aquecendo (3/15g)", "Aquecendo (3/15 giros)")]
        [InlineData("0, 3, 12", "0, 3, 12")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void Pretty_FixesAccentsForDisplay(string? raw, string expected) =>
            Assert.Equal(expected, CasinoDisplayText.Pretty(raw));

        [Theory]
        [InlineData("ATIVO (banca virtual • sem cliques) — aguardando próximo giro", "Aguardando próximo giro")]
        [InlineData("Armado — aguardando próximo giro", "Aguardando próximo giro")]
        [InlineData("SIMULAÇÃO • Aposta virtual em 9 alvo(s) (sem cliques)", "Aposta virtual em 9 casas")]
        [InlineData("Aguardando a mesa abrir para apostas...", "Aguardando a mesa abrir para apostas...")]
        [InlineData("", "")]
        public void ShortStatus_KeepsOnlyTheUsefulPart(string raw, string expected) =>
            Assert.Equal(expected, CasinoDisplayText.ShortStatus(raw));

        [Fact]
        public void Pretty_LeavesNoUnaccentedCatalogName()
        {
            foreach (var (_, label) in RoulettePaperSimulator.StrategyCatalog)
                Assert.DoesNotMatch("Duzia|Numero|Aleatori[ao]|Dinamico|Reversao|Empirica|\\b[123]a\\b", CasinoDisplayText.Pretty(label));
        }
    }
}
