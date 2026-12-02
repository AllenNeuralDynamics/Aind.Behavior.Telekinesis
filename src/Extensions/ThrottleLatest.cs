using Bonsai;
using System;
using System.ComponentModel;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Xml;
using System.Xml.Serialization;

[Combinator]
[Description("Rate-limits a sequence to at most one value per interval. Unlike GateInterval, the most recent value received during a closed window is emitted when the window ends, so the last value of a burst is never dropped.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class ThrottleLatest
{
    [XmlIgnore]
    [Description("The minimum interval between emitted values.")]
    public TimeSpan Interval
    {
        get { return interval; }
        set { interval = value; }
    }
    private TimeSpan interval = TimeSpan.FromMilliseconds(50);

    [Browsable(false)]
    [XmlElement("Interval")]
    public string IntervalXml
    {
        get { return XmlConvert.ToString(Interval); }
        set { Interval = XmlConvert.ToTimeSpan(value); }
    }

    public IObservable<TSource> Process<TSource>(IObservable<TSource> source)
    {
        return Observable.Create<TSource>(observer =>
        {
            var gate = new object();
            var timer = new SerialDisposable();
            var windowOpen = false;
            var hasPending = false;
            var completed = false;
            var pending = default(TSource);

            Action closeWindow = null;
            closeWindow = () =>
            {
                lock (gate)
                {
                    if (hasPending)
                    {
                        var value = pending;
                        hasPending = false;
                        pending = default(TSource);
                        observer.OnNext(value);
                        timer.Disposable = Scheduler.Default.Schedule(Interval, closeWindow);
                    }
                    else
                    {
                        windowOpen = false;
                        if (completed) observer.OnCompleted();
                    }
                }
            };

            var subscription = source.Subscribe(
                value =>
                {
                    lock (gate)
                    {
                        if (!windowOpen)
                        {
                            windowOpen = true;
                            observer.OnNext(value);
                            timer.Disposable = Scheduler.Default.Schedule(Interval, closeWindow);
                        }
                        else
                        {
                            pending = value;
                            hasPending = true;
                        }
                    }
                },
                error => { lock (gate) observer.OnError(error); },
                () =>
                {
                    lock (gate)
                    {
                        completed = true;
                        if (!windowOpen) observer.OnCompleted();
                    }
                });

            return new CompositeDisposable(subscription, timer);
        });
    }
}
