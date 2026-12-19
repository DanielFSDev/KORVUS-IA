namespace Korvus.Class
{

    internal static class UILabels
    {
        public static string T(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return text ?? string.Empty;

            return Map.TryGetValue(text, out var translated) ? translated : text;
        }

        private static readonly Dictionary<string, string> Map = new(StringComparer.Ordinal)
        {

            { "Aim Assist", "Assistência de Mira" },
            { "Aim Config", "Configuração de Mira" },
            { "Visual Overlay", "Overlay Visual" },
            { "Predictions", "Predições" },
            { "Auto Trigger", "TriggerBOT" },
            { "FOV Config", "Configuração de FOV" },
            { "Model Settings", "Configurações do Modelo" },
            { "Settings Menu", "Configurações" },
            { "Theme Settings", "Tema" },
            { "Screen Settings", "Configurações de Tela" },

            { "Constant AI Tracking", "Rastreamento Contínuo da IA" },
            { "Sticky Aim", "Mira Aderente" },
            { "EMA Smoothening", "Suavização EMA" },
            { "Cursor Check", "Verificação do Cursor" },
            { "Spray Mode", "Modo Spray" },
            { "FOV", "Mostrar Círculo do FOV" },
            { "Show Detected Player", "Caixas nos Personagens" },
            { "Show AI Confidence", "Mostrar % de Confiança" },
            { "Show Tracers", "Mostrar Linhas (Tracers)" },
            { "Smart Target Filter", "Filtro Anti-Falso-Positivo" },
            { "Masking", "Ignorar Área da Arma" },
            { "X Axis Percentage Adjustment", "Ajuste de Porcentagem (Eixo X)" },
            { "Y Axis Percentage Adjustment", "Altura da Mira por %" },
            { "Mouse Background Effect", "Efeito de Fundo do Mouse" },
            { "Debug Mode", "Modo de Depuração" },
            { "X Axis Only", "Liberar Eixo Y (Mover Y Livremente)" },

            { "Sticky Aim Threshold", "Limite da Mira Aderente" },
            { "Mouse Sensitivity (+/-)", "Sensibilidade do Mouse (+/-)" },
            { "Y Offset (Up/Down)", "Deslocamento Y (Baixo/Cima)" },
            { "Y Offset (%)", "Altura da Mira (%)" },
            { "X Offset (Left/Right)", "Deslocamento X (Esquerda/Direita)" },
            { "X Offset (%)", "Deslocamento X (%)" },
            { "Kalman Lead Time", "Antecipação Kalman" },
            { "WiseTheFox Lead Time", "Antecipação WiseTheFox" },
            { "Shalloe Lead Multiplier", "Multiplicador Shalloe" },
            { "Auto Trigger Delay", "TriggerBOT Delay" },
            { "Spray Click Delay", "Spray Click Delay" },
            { "FOV Size", "Tamanho do FOV" },
            { "Border Thickness", "Espessura da Caixa" },
            { "Opacity", "Opacidade da Caixa" },
            { "Thickness", "Espessura" },
            { "AI FPS Limit", "Limite de FPS da IA" },
            { "AI Minimum Confidence", "Confiança Mínima da IA" },

            { "Sensitivity", "Sensibilidade" },
            { "Offset", "Deslocamento" },
            { "Percent", "Porcentagem" },
            { "Seconds", "Segundos" },
            { "Frames", "Quadros" },
            { "Amount", "Quantidade" },
            { "Size", "Tamanho" },
            { "% Confidence", "% de Confiança" },

            { "Image Size", "Tamanho da Imagem" },
            { "AI Engine", "Motor de IA" },
            { "Target Class", "Classe Alvo" },
            { "Prediction Method", "Método de Predição" },
            { "Movement Path", "Trajetória do Movimento" },
            { "Mouse Movement Method", "Método de Movimento do Mouse" },
            { "Detection Area Type", "Tipo de Área de Detecção" },
            { "Aiming Boundaries Alignment", "Alinhamento dos Limites de Mira" },
            { "FOV Style", "Estilo do FOV" },

            { "Aim Keybind", "Tecla de Mira" },
            { "Second Aim Keybind", "Tecla de Mira Secundária" },
            { "Emergency Stop Keybind", "Tecla de Parada de Emergência" },
            { "Dynamic FOV Keybind", "Tecla do FOV Dinâmico" },

            { "Run Performance Helper", "Executar Ajuste de Desempenho" },
            { "Refresh Displays", "Atualizar Monitores" },

            { "FOV Color", "Cor do Círculo do FOV" },
            { "Detected Player Color", "Cor das Caixas" },

            { "Cubic Bezier", "Bézier Cúbica" },
            { "Exponential", "Exponencial" },
            { "Linear", "Linear" },
            { "Adaptive", "Adaptativo" },
            { "Perlin Noise", "Ruído Perlin" },

            { "Kalman Filter", "Filtro de Kalman" },
            { "Shall0e's Prediction", "Predição do Shall0e" },
            { "wisethef0x's EMA Prediction", "Predição EMA do wisethef0x" },

            { "Arduino COM Port", "Porta COM do Arduino" },

            { "Closest to Center Screen", "Mais Próximo ao Centro da Tela" },
            { "Closest to Mouse", "Mais Próximo ao Mouse" },

            { "Center", "Peito" },
            { "Top", "Cabeça" },
            { "Bottom", "Pé / Perna" },

            { "Circle", "Círculo" },
            { "Rectangle", "Retângulo" },

            { "OpenVino", "OpenVINO" },
            { "TensorRT", "TensorRT" },
            { "DirectML", "ONNX Runtime + DirectML" },

            { "Turn aim assist on or off. You must load a model first.", "Liga ou desliga a assistência de mira. Você precisa carregar um modelo primeiro." },
            { "Filters out false positives using shape/size checks and 2-frame confirmation.", "Filtra falsos positivos por proporção/tamanho da caixa e confirmação em 2 frames seguidos." },
            { "Ignores detections in the bottom-right weapon/viewmodel zone to reduce false positives.", "Ignora detecções no canto inferior direito (arma na mão) para reduzir falsos positivos." },
            { "Use exact height percentage on the target box instead of Top/Center/Bottom presets.", "Define a altura exata da mira em % da caixa do alvo em vez de usar Cabeça/Peito/Pé." },
            { "Exact vertical aim point on the box (15% = head, 38% = upper chest, 50% = center).", "Ponto vertical exato na caixa do personagem (15% = cabeça, 38% = peito alto, 50% = centro)." },
            { "Shows a transparent circle on screen representing the area considered by Aim Assist.", "Mostra um círculo transparente na tela representando a área considerada pela assistência de mira." },
            { "Diameter of the area where the AI detects targets. Updates the FOV circle in real time.", "Diâmetro da área onde a IA detecta alvos. Atualiza o círculo do FOV em tempo real." },
            { "Draws bounding boxes around all detected characters on screen, highlighting the primary target.", "Desenha caixas ao redor de todos os personagens detectados na tela, destacando o alvo principal." },
            { "Displays the AI confidence percentage above each detected character box.", "Exibe a porcentagem de confiança da IA acima de cada personagem detectado." },
            { "Draws a guide line from the screen to the primary detected target.", "Desenha uma linha guia até o alvo principal detectado." },
            { "Thickness of the detection box borders.", "Espessura da borda das caixas de detecção." },
            { "Transparency level of the character detection boxes.", "Nível de transparência das caixas nos personagens." },
            { "Always track targets without holding a key. When off, you must hold the aim keybind.", "Rastreia os alvos o tempo todo sem segurar tecla. Desligado, você precisa segurar a tecla de mira." },
            { "Lock onto a target until it moves out of range instead of switching targets.", "Trava em um alvo até ele sair do alcance, em vez de trocar de alvo." },
            { "How far a target must move before switching to a new one. Higher = stays locked longer.", "O quanto o alvo precisa se mover antes de trocar. Maior = fica travado por mais tempo." },
            { "The key you hold to activate aim assist.", "A tecla que você segura para ativar a assistência de mira." },
            { "An alternate key to activate aim assist.", "Uma tecla alternativa para ativar a assistência de mira." },
            { "How mouse movements are sent. Try different options if aim assist isn't working.", "Como os movimentos do mouse são enviados. Teste outras opções se a mira não funcionar." },
            { "The curve style used when moving to a target. Affects how natural the movement looks.", "O estilo da curva usada ao mover até o alvo. Afeta o quão natural o movimento parece." },
            { "How targets are prioritized. Center screen is best for most games.", "Como os alvos são priorizados. O centro da tela é o melhor para a maioria dos jogos." },
            { "Where to aim on the detected target box. Center is usually best.", "Onde mirar na caixa do alvo detectado. O centro geralmente é o melhor." },
            { "How fast the aim moves. Lower = faster and snappier, higher = slower and smoother.", "Quanto a mira anda por correção. Menor = mais suave e curto, maior = mais rápido." },
            { "Aim speed: how much of the distance to the target is covered each correction. ~45-65 is a good starting point.", "Velocidade da mira: quanto da distância até o alvo é coberto a cada correção. ~45-65 é um bom ponto de partida." },
            { "Enable the Y Offset (%) slider to adjust aim vertically by percentage.", "Ativa o controle de Deslocamento Y (%) para ajustar a mira verticalmente por porcentagem." },
            { "Enable the X Offset (%) slider to adjust aim horizontally by percentage.", "Ativa o controle de Deslocamento X (%) para ajustar a mira horizontalmente por porcentagem." },
            { "Move aim point up (negative) or down (positive) in pixels.", "Move o ponto de mira para cima (negativo) ou para baixo (positivo), em pixels." },
            { "Move aim point up or down as a percentage of the target box height.", "Move o ponto de mira para cima ou para baixo como porcentagem da altura da caixa do alvo." },
            { "Move aim point left (negative) or right (positive) in pixels.", "Move o ponto de mira para a esquerda (negativo) ou direita (positivo), em pixels." },
            { "Move aim point left or right as a percentage of the target box width.", "Move o ponto de mira para a esquerda ou direita como porcentagem da largura da caixa do alvo." },
            { "Predict where a moving target will be. Helps track fast-moving targets.", "Prevê onde um alvo em movimento estará. Ajuda a acompanhar alvos rápidos." },
            { "The algorithm used to predict target movement. Try different ones to see what works best.", "O algoritmo usado para prever o movimento do alvo. Teste os diferentes para ver qual funciona melhor." },
            { "How far ahead to predict target position. Higher = more prediction, may overshoot.", "O quanto prever à frente a posição do alvo. Maior = mais predição, pode passar do ponto." },
            { "How many frames ahead to predict. Higher = more prediction, may overshoot.", "Quantos quadros prever à frente. Maior = mais predição, pode passar do ponto." },
            { "Smooth out aim movements to reduce jitter and make tracking steadier.", "Suaviza os movimentos da mira para reduzir tremores e deixar o rastreamento mais estável." },
            { "How much smoothing to apply. Lower = smoother but slower, higher = faster but jittery.", "Quanta suavização aplicar. Menor = mais suave porém mais lento, maior = mais rápido porém trêmulo." },
            { "Automatically click when a target is detected in your crosshair area.", "Clica automaticamente quando um alvo é detectado na área da sua mira." },
            { "Only trigger when cursor is directly on target. More accurate but may miss some shots.", "Só dispara quando o cursor está exatamente no alvo. Mais preciso, mas pode perder tiros." },
            { "Hold down fire instead of single clicks. Good for automatic weapons.", "Mantém o tiro pressionado em vez de cliques únicos. Bom para armas automáticas." },
            { "Wait time before firing after detecting a target. Helps avoid accidental shots.", "Tempo de espera antes de atirar após detectar um alvo. Ajuda a evitar tiros acidentais." },
            { "Show a circle on screen indicating the detection area.", "Mostra um círculo na tela indicando a área de detecção." },
            { "The key to hold for switching to the dynamic FOV size.", "A tecla para segurar e mudar para o tamanho de FOV dinâmico." },
            { "Shape of the FOV overlay. Circle is most common.", "Formato do FOV. O círculo é o mais comum." },
            { "Size of the detection area. Smaller = more precise, larger = wider coverage.", "Tamanho da área de detecção. Menor = mais preciso, maior = cobre mais." },
            { "Resolution the AI uses for detection. Smaller = faster but less accurate.", "Resolução que a IA usa para detecção. Menor = mais rápido, porém menos preciso." },
            { "Caps the AI loop to reduce CPU/GPU load. 0 keeps Korvus running at full speed.", "Limita o loop da IA para reduzir o uso de CPU/GPU. 0 mantém em velocidade máxima." },
            { "Open the performance helper again for the currently loaded model.", "Abre novamente o ajuste de desempenho para o modelo carregado." },
            { "Which type of target to aim at. Best Confidence picks the most certain detection.", "Qual tipo de alvo mirar. Melhor Confiança escolhe a detecção mais certeira." },
            { "How sure the AI must be before targeting. Higher = fewer false detections but may miss targets.", "O quão certa a IA precisa estar antes de mirar. Maior = menos detecções falsas, mas pode perder alvos." },
            { "Press this key to immediately stop all aim assist functions.", "Pressione esta tecla para parar imediatamente todas as funções de mira." },
            { "Show a visual effect on the UI when moving your mouse.", "Mostra um efeito visual na interface ao mover o mouse." },
            { "Show extra information useful for troubleshooting problems.", "Mostra informações extras úteis para diagnosticar problemas." },
            { "Hide the overlay from screen recordings and streams. - Appears in system tray.", "Esconde a sobreposição de gravações e transmissões. - Aparece na bandeja do sistema." },
            { "Update the list of available monitors.", "Atualiza a lista de monitores disponíveis." },
        };
    }
}
