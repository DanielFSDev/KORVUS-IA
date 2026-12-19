using System.Drawing;

namespace Korvus.AILogic
{
    public struct Prediction
    {
        public RectangleF Rectangle { get; set; }
        public float Confidence { get; set; }
        public int ClassId { get; set; }
        public string ClassName { get; set; }
        public float CenterXTranslated { get; set; }
        public float CenterYTranslated { get; set; }
        public float ScreenCenterX { get; set; }
        public float ScreenCenterY { get; set; }

        public Prediction()
        {
            Rectangle = default;
            Confidence = 0;
            ClassId = 0;
            ClassName = "Enemy";
            CenterXTranslated = 0;
            CenterYTranslated = 0;
            ScreenCenterX = 0;
            ScreenCenterY = 0;
        }
    }
}
