// BaseDeviceAPI.cs
// The Python-facing base class that every device API extends.
// Provides all the messaging and discovery methods automatically.
// Supports cooperative CancellationToken wakeup so stopping a script wakes
// wait_for_message() / wait_for_topic() immediately with zero thread leaks.

using System;
using System.Threading;

public abstract class BaseDeviceAPI
{
    protected readonly string _name;
    protected readonly string _type;
    protected CancellationToken _cancellationToken = CancellationToken.None;

    protected BaseDeviceAPI(string name, string type)
    {
        _name = name;
        _type = type;
    }

    internal void BindCancellation(CancellationToken token)
    {
        _cancellationToken = token;
    }

    protected void ThrowIfCancelled()
    {
        _cancellationToken.ThrowIfCancellationRequested();
    }

    protected void SleepCancelable(int milliseconds)
    {
        if (_cancellationToken.CanBeCanceled)
        {
            if (_cancellationToken.WaitHandle.WaitOne(milliseconds))
                _cancellationToken.ThrowIfCancellationRequested();
        }
        else
        {
            Thread.Sleep(milliseconds);
        }
    }

    // ── Identity ───────────────────────────────────────────────────────────

    public string name => _name;
    public string type => _type;

    // ── Messaging ──────────────────────────────────────────────────────────

    public void send(string to, string topic, string data = "")
    {
        ThrowIfCancelled();
        DeviceBus.Send(to, topic, data, _name);
    }

    public void broadcast(string topic, string data = "")
    {
        ThrowIfCancelled();
        DeviceBus.Broadcast(topic, data, _name);
    }

    // ── Receiving ──────────────────────────────────────────────────────────

    public object receive()
    {
        ThrowIfCancelled();
        var msg = DeviceBus.Poll(_name);
        return msg == null ? null : new PythonMessage(msg);
    }

    public object wait_for_message(float timeoutSecs = 30f)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSecs);
        while (DateTime.UtcNow < deadline)
        {
            ThrowIfCancelled();
            var msg = DeviceBus.Poll(_name);
            if (msg != null) return new PythonMessage(msg);
            SleepCancelable(20);
        }
        return null;
    }

    public object wait_for_topic(string topic, float timeoutSecs = 30f)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSecs);
        while (DateTime.UtcNow < deadline)
        {
            ThrowIfCancelled();
            var msg = DeviceBus.Poll(_name);
            if (msg != null && msg.Topic == topic) return new PythonMessage(msg);
            SleepCancelable(20);
        }
        return null;
    }

    // ── Status board ───────────────────────────────────────────────────────

    public void report(string key, string value)
    {
        ThrowIfCancelled();
        DeviceBus.SetStatus(_name, key, value);
    }

    public string get_status(string deviceName, string key)
    {
        ThrowIfCancelled();
        return DeviceBus.GetStatus(deviceName, key);
    }

    // ── Discovery ──────────────────────────────────────────────────────────

    public string[] find_devices()
    {
        ThrowIfCancelled();
        return DeviceRegistry.GetNames();
    }

    public string[] find_devices(string deviceType)
    {
        ThrowIfCancelled();
        return DeviceRegistry.GetNamesOfType(deviceType);
    }

    // ── Python message wrapper ─────────────────────────────────────────────

    public class PythonMessage
    {
        private readonly DeviceBus.Message _msg;
        public PythonMessage(DeviceBus.Message msg) => _msg = msg;

        public string sender => _msg.From;
        public string topic  => _msg.Topic;
        public string data   => _msg.Data;

        public override string ToString()
            => $"[{_msg.Topic}] from {_msg.From}: {_msg.Data}";
    }
}
