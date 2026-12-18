using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private void BoardGraphicsEnter(object sender, MouseEventArgs e)
    {
        if (preferences is { ShowHardwareArtwork: true, HoverEffects: true } && UiMotion.CanAnimate(BoardGraphics))
            GraphicsFanRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1100))
            {
                RepeatBehavior = RepeatBehavior.Forever
            });
    }

    private void BoardGraphicsLeave(object sender, MouseEventArgs e) => StopBoardFan();

    private void BoardGraphicsVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
            StopBoardFan();
    }

    private void StopBoardFan() => GraphicsFanRotation?.BeginAnimation(RotateTransform.AngleProperty, null);

    private void MaintenanceTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!webReady && IsLoaded && ReferenceEquals(sender, e.Source) && sender is TabControl { SelectedContent: FrameworkElement panel })
            UiMotion.Enter(panel);
    }

    private void CompleteTaskSound()
    {
        if (preferences.TaskSounds)
            CompletionSound.Play();
    }
}
