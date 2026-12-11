using Pinnacle21.Define.Models;

namespace Pinnacle21.Define;

public interface IStudyParser
{
    Study Parse();
    void AddGeneratorListener(IGeneratorListener listener);
}

public interface IGeneratorListener
{
    void GeneratorProgressUpdated(GeneratorEvent value);
    void GeneratorStarted(GeneratorEvent value);
    void GeneratorStopped(GeneratorEvent value);
}

public enum GeneratorState { Parsing, Processing, Generating, Completed }

public sealed class GeneratorEvent
{
    public GeneratorEvent(GeneratorState? state, long current, long maximum, string? name)
    {
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        State = state; Current = current; Maximum = maximum; Name = name;
    }
    public GeneratorEvent(GeneratorState? state, long current, string? name) : this(state, current, -1, name) { }
    public GeneratorEvent(GeneratorState? state, string? name) : this(state, -1, -1, name) { }
    public GeneratorEvent(GeneratorState? state, long current) : this(state, current, -1, null) { }
    public GeneratorEvent() : this(null, -1, -1, null) { }
    public long Timestamp { get; }
    public GeneratorState? State { get; }
    public long Current { get; }
    public long Maximum { get; }
    public string? Name { get; }
    public GeneratorEvent? Subevent { get; set; }
}

public sealed class EventDispatcher
{
    private readonly List<IGeneratorListener> listeners = [];
    private readonly object gate = new();
    public void Add(IGeneratorListener listener) { lock (gate) if (!listeners.Contains(listener)) listeners.Add(listener); }
    public void Clear() { lock (gate) listeners.Clear(); }
    public bool Remove(IGeneratorListener listener) { lock (gate) return listeners.Remove(listener); }
    public void FireTaskStart(string name, long current, long maximum) => Dispatch(new(GeneratorState.Processing, current, maximum, name), (listener, value) => listener.GeneratorProgressUpdated(value));
    public void FireTaskIncrement(string name, long current, long maximum) => FireTaskStart(name, current, maximum);
    public void FireTaskCompleted(string name, long current, long maximum) => Dispatch(new(GeneratorState.Completed, current, maximum, name), (listener, value) => listener.GeneratorProgressUpdated(value));
    public void FireGenerating(string path) => Dispatch(new(GeneratorState.Generating, path), (listener, value) => listener.GeneratorProgressUpdated(value));
    public void FireStarted() => Dispatch(new(), (listener, value) => listener.GeneratorStarted(value));
    public void FireStopped() => Dispatch(new(), (listener, value) => listener.GeneratorStopped(value));
    private void Dispatch(GeneratorEvent value, Action<IGeneratorListener, GeneratorEvent> action)
    {
        IGeneratorListener[] snapshot;
        lock (gate) snapshot = listeners.ToArray();
        foreach (var listener in snapshot) lock (listener) action(listener, value);
    }
}
