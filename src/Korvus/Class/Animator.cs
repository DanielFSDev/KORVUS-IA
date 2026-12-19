using System.Windows;
using System.Windows.Media.Animation;

namespace Korvus.Class
{
    public static class Animator
    {
        public static Storyboard StoryBoard = new();
        private static TimeSpan duration = TimeSpan.FromMilliseconds(500);

        private static readonly IEasingFunction Smooth = new QuarticEase
        {
            EasingMode = EasingMode.EaseInOut
        };

        public static void Fade(DependencyObject Object)
        {
            if (Object is not UIElement element) return;

            DoubleAnimation fadeIn = new()
            {
                From = 0.0,
                To = 1.0,
                Duration = new Duration(duration),
            };
            element.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        }

        public static void FadeOut(DependencyObject Object)
        {
            if (Object is not UIElement element) return;

            DoubleAnimation fade = new()
            {
                From = 1.0,
                To = 0.0,
                Duration = new Duration(duration),
            };
            element.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public static void ObjectShift(Duration speed, DependencyObject Object, Thickness Get, Thickness Set)
        {
            if (Object is not FrameworkElement element) return;

            ThicknessAnimation animation = new()
            {
                From = Get,
                To = Set,
                Duration = speed,
                EasingFunction = Smooth,
            };
            element.BeginAnimation(FrameworkElement.MarginProperty, animation);
        }

        public static void WidthShift(Duration speed, FrameworkElement element, double originalSize, double newSize)
        {
            var animation = new DoubleAnimation
            {
                From = originalSize,
                To = newSize,
                Duration = speed,
                EasingFunction = new QuarticEase()
            };

            element.BeginAnimation(FrameworkElement.WidthProperty, animation);
        }

        public static void HeightShift(Duration speed, FrameworkElement element, double originalSize, double newSize)
        {
            var animation = new DoubleAnimation
            {
                From = originalSize,
                To = newSize,
                Duration = speed,
                EasingFunction = new QuarticEase()
            };

            element.BeginAnimation(FrameworkElement.HeightProperty, animation);
        }
    }
}