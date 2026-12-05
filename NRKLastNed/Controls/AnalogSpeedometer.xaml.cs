using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NRKLastNed.Controls
{
    public partial class AnalogSpeedometer : UserControl
    {
        private static readonly SolidColorBrush BrushGreen = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2ECC71"));
        private static readonly SolidColorBrush BrushYellow = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F1C40F"));
        private static readonly SolidColorBrush BrushRed = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E74C3C"));

        private static readonly QuadraticEase SharedEase = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        private readonly DoubleAnimation _needleAnimation;
        private double _currentTargetAngle = -90.0;

        // 1 % = 1,8°; mindre endringer animeres ikke
        private const double MinAnimatedAngle = 1.8;

        static AnalogSpeedometer()
        {
            BrushGreen.Freeze();
            BrushYellow.Freeze();
            BrushRed.Freeze();
            SharedEase.Freeze();
        }

        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register(
                nameof(Value),
                typeof(double),
                typeof(AnalogSpeedometer),
                new PropertyMetadata(0.0, OnValueChanged));

        public static readonly DependencyProperty LabelProperty =
            DependencyProperty.Register(
                nameof(Label),
                typeof(string),
                typeof(AnalogSpeedometer),
                new PropertyMetadata("METER"));

        public static readonly DependencyProperty UnitProperty =
            DependencyProperty.Register(
                nameof(Unit),
                typeof(string),
                typeof(AnalogSpeedometer),
                new PropertyMetadata("%"));

        /// <summary>
        /// Når satt (f.eks. "x10"), vises denne i stedet for prosent i den digitale visningen.
        /// </summary>
        public static readonly DependencyProperty SpeedTextProperty =
            DependencyProperty.Register(
                nameof(SpeedText),
                typeof(string),
                typeof(AnalogSpeedometer),
                new PropertyMetadata("", OnTextChanged));

        /// <summary>
        /// Temperatur som vises under verdien (f.eks. "62 °C"). Tom = skjules.
        /// </summary>
        public static readonly DependencyProperty TemperatureTextProperty =
            DependencyProperty.Register(
                nameof(TemperatureText),
                typeof(string),
                typeof(AnalogSpeedometer),
                new PropertyMetadata("", OnTextChanged));

        public string SpeedText
        {
            get => (string)GetValue(SpeedTextProperty);
            set => SetValue(SpeedTextProperty, value);
        }

        public string TemperatureText
        {
            get => (string)GetValue(TemperatureTextProperty);
            set => SetValue(TemperatureTextProperty, value);
        }

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public string Label
        {
            get => (string)GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public string Unit
        {
            get => (string)GetValue(UnitProperty);
            set => SetValue(UnitProperty, value);
        }

        public AnalogSpeedometer()
        {
            InitializeComponent();

            _needleAnimation = new DoubleAnimation
            {
                Duration = TimeSpan.FromMilliseconds(600),
                EasingFunction = SharedEase
            };
            // 30 bilder/s er nok for en liten nål, og halverer renderarbeidet mens den beveger seg
            Timeline.SetDesiredFrameRate(_needleAnimation, 30);

            Loaded += (s, e) => UpdateVisuals(Value, isInitial: true);
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AnalogSpeedometer control)
            {
                control.UpdateVisuals((double)e.NewValue, isInitial: false);
            }
        }

        private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AnalogSpeedometer control)
            {
                control.UpdateTexts(Math.Clamp(control.Value, 0.0, 100.0));
            }
        }

        private void UpdateTexts(double clamped)
        {
            if (txtValue == null || txtSub == null) return;

            string percent = $"{clamped:0}{Unit}";
            bool showSpeed = !string.IsNullOrEmpty(SpeedText);
            txtValue.Text = showSpeed ? SpeedText : percent;

            string temp = TemperatureText ?? "";
            txtSub.Text = showSpeed
                ? (string.IsNullOrEmpty(temp) ? percent : $"{percent} · {temp}")
                : temp;
        }

        private void UpdateVisuals(double val, bool isInitial)
        {
            if (needleTransform == null || txtValue == null) return;

            double clamped = Math.Clamp(val, 0.0, 100.0);
            double targetAngle = (clamped / 100.0) * 180.0 - 90.0;

            if (isInitial)
            {
                needleTransform.Angle = targetAngle;
                _currentTargetAngle = targetAngle;
            }
            else if (Math.Abs(targetAngle - _currentTargetAngle) >= MinAnimatedAngle)
            {
                // Små endringer synes ikke, men ville startet en ny animasjon (og rendering) hvert sekund
                _currentTargetAngle = targetAngle;
                _needleAnimation.To = targetAngle;
                needleTransform.BeginAnimation(RotateTransform.AngleProperty, _needleAnimation);
            }

            UpdateTexts(clamped);

            if (clamped < 50.0)
            {
                txtValue.Foreground = BrushGreen;
            }
            else if (clamped < 75.0)
            {
                txtValue.Foreground = BrushYellow;
            }
            else
            {
                txtValue.Foreground = BrushRed;
            }
        }
    }
}
