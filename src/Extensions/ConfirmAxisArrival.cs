using Bonsai;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;

public enum AxisArrivalEventType
{
    Command,
    Arrived,
    Failed
}

public class AxisArrivalEvent
{
    public AxisArrivalEventType EventType { get; set; }
    public double Target { get; set; }
    public double? Position { get; set; }
    public int Attempt { get; set; }
    public double ElapsedSeconds { get; set; }

    public bool IsCommand { get { return EventType == AxisArrivalEventType.Command; } }
    public bool IsFinal { get { return EventType != AxisArrivalEventType.Command; } }
    public bool HasArrived { get { return EventType == AxisArrivalEventType.Arrived; } }
}

[Combinator]
[Description("Commands a single axis to a target position and confirms arrival against live position feedback. " +
             "Emits a Command event for each (re)try, then exactly one final Arrived or Failed event and completes.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class ConfirmAxisArrival
{
    [Description("Maximum absolute difference (mm) between feedback and target to count as arrived.")]
    public double Tolerance
    {
        get { return tolerance; }
        set { tolerance = value; }
    }
    private double tolerance = 0.05;

    [Description("Time (s) to wait for arrival after each command before retrying.")]
    public double AttemptTimeout
    {
        get { return attemptTimeout; }
        set { attemptTimeout = value; }
    }
    private double attemptTimeout = 1.0;

    [Description("Total number of commands sent before reporting failure.")]
    public int MaxAttempts
    {
        get { return maxAttempts; }
        set { maxAttempts = value; }
    }
    private int maxAttempts = 3;

    // Source1: target position (mm); only the first value is used.
    // Source2: live axis position feedback (mm).
    public IObservable<AxisArrivalEvent> Process(IObservable<double> target, IObservable<double> position)
    {
        return target.Take(1).SelectMany(targetValue => Observable.Create<AxisArrivalEvent>(observer =>
        {
            var gate = new object();
            var stopwatch = Stopwatch.StartNew();
            var timer = new SerialDisposable();
            var feedback = new SingleAssignmentDisposable();
            var attempt = 0;
            var done = false;
            double? lastPosition = null;
            var maxAttempts = Math.Max(1, MaxAttempts);
            var timeout = TimeSpan.FromSeconds(AttemptTimeout);
            var tolerance = Tolerance;

            Func<AxisArrivalEventType, AxisArrivalEvent> createEvent = eventType => new AxisArrivalEvent
            {
                EventType = eventType,
                Target = targetValue,
                Position = lastPosition,
                Attempt = attempt,
                ElapsedSeconds = stopwatch.Elapsed.TotalSeconds
            };

            Action finish = null;
            Action sendCommand = null;
            sendCommand = () =>
            {
                attempt++;
                observer.OnNext(createEvent(AxisArrivalEventType.Command));
                timer.Disposable = Scheduler.Default.Schedule(timeout, () =>
                {
                    lock (gate)
                    {
                        if (done) return;
                        if (attempt < maxAttempts) sendCommand();
                        else finish();
                    }
                });
            };
            finish = () =>
            {
                done = true;
                timer.Dispose();
                observer.OnNext(createEvent(AxisArrivalEventType.Failed));
                observer.OnCompleted();
            };

            lock (gate) sendCommand();

            feedback.Disposable = position.Subscribe(
                value =>
                {
                    lock (gate)
                    {
                        if (done) return;
                        lastPosition = value;
                        if (Math.Abs(value - targetValue) <= tolerance)
                        {
                            done = true;
                            timer.Dispose();
                            observer.OnNext(createEvent(AxisArrivalEventType.Arrived));
                            observer.OnCompleted();
                        }
                    }
                },
                error => { lock (gate) observer.OnError(error); });

            return new CompositeDisposable(feedback, timer);
        }));
    }
}
