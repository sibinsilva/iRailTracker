using CommunityToolkit.Mvvm.ComponentModel;

namespace iRailTracker.Model
{
    public enum LateState
    {
        OnTime,
        Early,
        Delayed
    }

    public partial class TrainJourney : ObservableObject
    {
        public string TrainCode { get; set; } = string.Empty;

        /// <summary>Service date reported by Irish Rail ("dd MMM yyyy"); differs from today for trains running past midnight.</summary>
        public string TrainDate { get; set; } = string.Empty;
        public string Origin { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string CurrentStatus { get; set; } = string.Empty;
        public string LastLocation { get; set; } = string.Empty;
        public string DueIn { get; set; } = string.Empty;

        /// <summary>Big number for the countdown ("4", or "Due").</summary>
        public string DueValue { get; set; } = string.Empty;

        /// <summary>Unit shown beneath the countdown ("min", or "now").</summary>
        public string DueUnit { get; set; } = string.Empty;

        public string ExpectedArrival { get; set; } = string.Empty;

        /// <summary>Display text such as "Arr 10:34 am" or "Dep 10:34 am" (for trains that start here).</summary>
        public string ExpectedTimeLabel { get; set; } = string.Empty;
        public string Late { get; set; } = string.Empty;
        public string LateDisplay { get; set; } = string.Empty;
        public LateState LateState { get; set; } = LateState.OnTime;
        public string Direction { get; set; } = string.Empty;
        public string TrainType { get; set; } = string.Empty;

        public bool IsOnTime => LateState == LateState.OnTime;
        public bool IsEarly => LateState == LateState.Early;
        public bool IsDelayed => LateState == LateState.Delayed;

#pragma warning disable MVVMTK0045 // Partial-property ObservableProperty isn't generating for this project; field-based is fine since we don't publish Native AOT.
        [ObservableProperty]
        private bool isTracking;
#pragma warning restore MVVMTK0045
    }
}
