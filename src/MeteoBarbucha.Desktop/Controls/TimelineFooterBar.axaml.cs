using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace MeteoBarbucha.Desktop.Controls
{
    public partial class TimelineFooterBar : UserControl
    {
        public static readonly StyledProperty<bool> IsPlayingProperty =
            AvaloniaProperty.Register<TimelineFooterBar, bool>(nameof(IsPlaying), false);

        public static readonly StyledProperty<int> CurrentStepIndexProperty =
            AvaloniaProperty.Register<TimelineFooterBar, int>(
                nameof(CurrentStepIndex),
                0,
                defaultBindingMode: BindingMode.TwoWay);

        public static readonly StyledProperty<int> MaxStepIndexProperty =
            AvaloniaProperty.Register<TimelineFooterBar, int>(nameof(MaxStepIndex), 0);

        public static readonly StyledProperty<string> CurrentStepLabelProperty =
            AvaloniaProperty.Register<TimelineFooterBar, string>(nameof(CurrentStepLabel), "");

        public static readonly StyledProperty<string> DataSpanTextProperty =
            AvaloniaProperty.Register<TimelineFooterBar, string>(nameof(DataSpanText), "Data: připraveno");

        public static readonly StyledProperty<string> CursorReadoutTextProperty =
            AvaloniaProperty.Register<TimelineFooterBar, string>(nameof(CursorReadoutText), "");

        public static readonly StyledProperty<string> RightStatusTextProperty =
            AvaloniaProperty.Register<TimelineFooterBar, string>(nameof(RightStatusText), "");

        public static readonly StyledProperty<ICommand> StepBackCommandProperty =
            AvaloniaProperty.Register<TimelineFooterBar, ICommand>(nameof(StepBackCommand));

        public static readonly StyledProperty<ICommand> TogglePlayCommandProperty =
            AvaloniaProperty.Register<TimelineFooterBar, ICommand>(nameof(TogglePlayCommand));

        public static readonly StyledProperty<ICommand> StepForwardCommandProperty =
            AvaloniaProperty.Register<TimelineFooterBar, ICommand>(nameof(StepForwardCommand));

        public static readonly DirectProperty<TimelineFooterBar, string> PlayButtonLabelProperty =
            AvaloniaProperty.RegisterDirect<TimelineFooterBar, string>(
                nameof(PlayButtonLabel),
                o => o.PlayButtonLabel);

        public static readonly DirectProperty<TimelineFooterBar, bool> HasMultipleStepsProperty =
            AvaloniaProperty.RegisterDirect<TimelineFooterBar, bool>(
                nameof(HasMultipleSteps),
                o => o.HasMultipleSteps);

        public static readonly DirectProperty<TimelineFooterBar, bool> HasStepLabelProperty =
            AvaloniaProperty.RegisterDirect<TimelineFooterBar, bool>(
                nameof(HasStepLabel),
                o => o.HasStepLabel);

        public static readonly DirectProperty<TimelineFooterBar, bool> HasRightStatusProperty =
            AvaloniaProperty.RegisterDirect<TimelineFooterBar, bool>(
                nameof(HasRightStatus),
                o => o.HasRightStatus);

        private string _playButtonLabel = "▶ Přehrát";
        private bool _hasMultipleSteps;
        private bool _hasStepLabel;
        private bool _hasRightStatus;

        public bool IsPlaying
        {
            get => GetValue(IsPlayingProperty);
            set => SetValue(IsPlayingProperty, value);
        }

        public int CurrentStepIndex
        {
            get => GetValue(CurrentStepIndexProperty);
            set => SetValue(CurrentStepIndexProperty, value);
        }

        public int MaxStepIndex
        {
            get => GetValue(MaxStepIndexProperty);
            set => SetValue(MaxStepIndexProperty, value);
        }

        public string CurrentStepLabel
        {
            get => GetValue(CurrentStepLabelProperty);
            set => SetValue(CurrentStepLabelProperty, value);
        }

        public string DataSpanText
        {
            get => GetValue(DataSpanTextProperty);
            set => SetValue(DataSpanTextProperty, value);
        }

        public string CursorReadoutText
        {
            get => GetValue(CursorReadoutTextProperty);
            set => SetValue(CursorReadoutTextProperty, value);
        }

        public string RightStatusText
        {
            get => GetValue(RightStatusTextProperty);
            set => SetValue(RightStatusTextProperty, value);
        }

        public ICommand StepBackCommand
        {
            get => GetValue(StepBackCommandProperty);
            set => SetValue(StepBackCommandProperty, value);
        }

        public ICommand TogglePlayCommand
        {
            get => GetValue(TogglePlayCommandProperty);
            set => SetValue(TogglePlayCommandProperty, value);
        }

        public ICommand StepForwardCommand
        {
            get => GetValue(StepForwardCommandProperty);
            set => SetValue(StepForwardCommandProperty, value);
        }

        public string PlayButtonLabel
        {
            get => _playButtonLabel;
            private set => SetAndRaise(PlayButtonLabelProperty, ref _playButtonLabel, value);
        }

        public bool HasMultipleSteps
        {
            get => _hasMultipleSteps;
            private set => SetAndRaise(HasMultipleStepsProperty, ref _hasMultipleSteps, value);
        }

        public bool HasStepLabel
        {
            get => _hasStepLabel;
            private set => SetAndRaise(HasStepLabelProperty, ref _hasStepLabel, value);
        }

        public bool HasRightStatus
        {
            get => _hasRightStatus;
            private set => SetAndRaise(HasRightStatusProperty, ref _hasRightStatus, value);
        }

        public TimelineFooterBar()
        {
            InitializeComponent();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsPlayingProperty)
                PlayButtonLabel = IsPlaying ? "⏸ Pauza" : "▶ Přehrát";
            else if (change.Property == MaxStepIndexProperty)
                HasMultipleSteps = MaxStepIndex > 0;
            else if (change.Property == CurrentStepLabelProperty)
                HasStepLabel = !string.IsNullOrWhiteSpace(CurrentStepLabel);
            else if (change.Property == RightStatusTextProperty)
                HasRightStatus = !string.IsNullOrWhiteSpace(RightStatusText);
        }
    }
}
