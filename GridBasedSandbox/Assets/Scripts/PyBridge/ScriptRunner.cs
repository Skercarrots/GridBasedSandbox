using UnityEngine;
using IronPython.Hosting;
using Microsoft.Scripting.Hosting;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Stopwatch = System.Diagnostics.Stopwatch;

public class ScriptRunner : MonoBehaviour
{
    public enum ScriptStatus
    {
        Idle      = 0,
        Running   = 1,
        Completed = 2,
        Stopped   = 3,
        Error     = 4,
        TimedOut  = 5
    }

    public readonly struct LogEntry
    {
        public readonly string  Message;
        public readonly LogType Type;
        public LogEntry(string message, LogType type) { Message = message; Type = type; }
    }

    [Header("Device")]
    [Tooltip("Drag any GameObject that has an IScriptableDevice component here.")]
    [SerializeField] private MonoBehaviour device;

    [Header("Security")]
    [Tooltip("Seconds before a running script is force-stopped. Set to 0 (or negative) for NO timeout.")]
    [SerializeField] private float scriptTimeout = 10f;

    public void SetTimeout(float seconds) => scriptTimeout = seconds;
    public float ScriptTimeout => scriptTimeout;

    [Header("Debug")]
    [SerializeField] private bool verbose = true;

    public bool Verbose { get => verbose; set => verbose = value; }

    public static event Action<ScriptRunner, string, LogType> OnAnyPythonOutput;
    public event Action<string, LogType> OnOutput;

    // Live registry of runners so Editor Play-Mode exit cleanly halts all background threads.
    private static readonly List<ScriptRunner> ActiveRunners = new();

    private readonly ConcurrentQueue<LogEntry> _outputQueue = new();
    private readonly ConcurrentQueue<Action>   _actionQueue = new();
    private readonly List<LogEntry>            _recentOutput = new(32);
    private const int MaxRecentOutput = 48;

    private readonly ManualResetEventSlim _stepDone = new(false);
    private CancellationTokenSource       _cts;
    private Thread                        _pythonThread;
    private IScriptableDevice             _waitingForDevice;
    private Exception                     _lastActionException;

    private volatile bool         _scriptRunning;
    private volatile bool         _cancelRequested;
    // True while the Python thread is still creating the engine / importing stdlib modules
    // (before sys.settrace cooperative cancellation is installed). Thread.Abort during this
    // phase can natively crash Mono mid-import, so StopScript waits it out instead.
    private volatile bool         _inEngineStartup;
    private volatile bool         _executingUserCode;
    private volatile ScriptStatus _status = ScriptStatus.Idle;
    private volatile int          _totalActionsExecuted;
    private Stopwatch             _runStopwatch;
    private string                _lastError = string.Empty;
    private string                _currentSourceCode = string.Empty;

    public bool                     IsScriptRunning      => _scriptRunning;
    public bool                     IsThreadAlive        => _pythonThread != null && _pythonThread.IsAlive;
    /// <summary>True once the sandbox is ready and player code is actually executing (cooperative cancellation active).</summary>
    public bool                     IsExecutingUserCode  => _executingUserCode;
    public ScriptStatus             Status               => _status;
    public float                    ElapsedScriptTime    => (_scriptRunning && _runStopwatch != null) ? (float)_runStopwatch.Elapsed.TotalSeconds : 0f;
    public string                   ActiveDeviceName     => (device is IScriptableDevice sd) ? sd.DeviceName : (device != null ? device.gameObject.name : "None");
    public string                   ActiveDeviceVarName  => (device is IScriptableDevice sd) ? sd.VariableName : "device";
    public MonoBehaviour            DeviceComponent      => device;
    public string                   LastError            => _lastError;
    public string                   CurrentSourceCode    => _currentSourceCode;
    public int                      TotalActionsExecuted => _totalActionsExecuted;
    public IReadOnlyList<LogEntry>  RecentOutput         => _recentOutput;

    public void SetDevice(MonoBehaviour dev) => device = dev;

    private const string SANDBOX_SETUP = @"
import sys
import math
import random

def _agy_install_trace(_chk, _settrace):
    def _t(frame, event, arg):
        _chk()
        return _t
    try:
        _settrace(_t)
    except Exception:
        pass

_agy_install_trace(_agy_check_cancel, sys.settrace)

_allowed = {'math': math, 'random': random}

import builtins as _builtins
def _safe_import(name, *args, _allowed=_allowed, **kwargs):
    if name in _allowed:
        return _allowed[name]
    raise ImportError(f""import of '{name}' is not allowed"")
_builtins.__import__ = _safe_import

del _builtins.open
del _builtins.eval
del _builtins.exec
del _builtins.compile

sys.modules['clr'] = None

del sys, _builtins, _allowed, _agy_install_trace, _agy_check_cancel
";

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
    private static void RegisterPlayModeExitCleanup()
    {
        UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
    }

    private static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
    {
        if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode ||
            state == UnityEditor.PlayModeStateChange.EnteredEditMode)
        {
            StopAllActiveRunners();
        }
    }
#endif

    public static void StopAllActiveRunners()
    {
        for (int i = ActiveRunners.Count - 1; i >= 0; i--)
        {
            var r = ActiveRunners[i];
            if (r != null) r.StopScript();
        }
    }

    private void OnEnable()
    {
        if (!ActiveRunners.Contains(this))
            ActiveRunners.Add(this);
    }

    private void OnDisable()
    {
        StopScript();
        ActiveRunners.Remove(this);
    }

    private void OnDestroy()
    {
        StopScript();
        ActiveRunners.Remove(this);
        _stepDone.Dispose();
        _cts?.Dispose();
        _cts = null;
    }

    private void OnApplicationQuit()
    {
        StopScript();
    }

    public void ClearRecentOutput() => _recentOutput.Clear();

    public void RunScript(string code)
    {
        StopScript();

        if (!ActiveRunners.Contains(this))
            ActiveRunners.Add(this);

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        _cancelRequested      = false;
        _inEngineStartup      = true;
        _executingUserCode    = false;
        _scriptRunning        = true;
        _status               = ScriptStatus.Running;
        _lastError            = string.Empty;
        _currentSourceCode    = code ?? string.Empty;
        _totalActionsExecuted = 0;
        _waitingForDevice     = null;
        _lastActionException  = null;
        _runStopwatch         = Stopwatch.StartNew();

        // Capture API & paths on main thread — Unity API calls are forbidden on background threads
        string libPath = System.IO.Path.Combine(Application.streamingAssetsPath, "IronPython/Lib");
        string varName = null;
        BaseDeviceAPI api = null;

        if (device is IScriptableDevice sd)
        {
            varName = sd.VariableName;
            api     = sd.CreateAPI(this);
            api?.BindCancellation(ct);

            if (device is RobotController rc && rc != null)
            {
                rc.EnsureInitialized();
                if (rc.TraceLogger != null && rc.TraceLogger.ShouldRecord)
                    rc.TraceLogger.StartNewSession("ScriptRun");
            }

            if (verbose)
                Debug.Log($"[ScriptRunner] Starting script on device '{sd.DeviceName}' (var: {varName})");
        }
        else if (verbose)
        {
            Debug.LogWarning("[ScriptRunner] No IScriptableDevice assigned — no device API will be injected.");
        }

        Action cancelCheck = () =>
        {
            if (_cancelRequested || ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);
        };

        string scriptCopy = _currentSourceCode;

        _pythonThread = new Thread(() =>
        {
            ScriptEngine engine = null;
            try
            {
                var options = new Dictionary<string, object>
                {
                    ["Frames"]  = true,
                    ["Tracing"] = true
                };
                engine = Python.CreateEngine(options);
                var scope = engine.CreateScope();

                var outputStream = new OutputCaptureStream(
                    text =>
                    {
                        if (verbose) Debug.Log($"[Python] {text}");
                        _outputQueue.Enqueue(new LogEntry(text, LogType.Log));
                    });
                var errorStream = new OutputCaptureStream(
                    text =>
                    {
                        Debug.LogError($"[Python Error] {text}");
                        _outputQueue.Enqueue(new LogEntry(text, LogType.Error));
                    });
                engine.Runtime.IO.SetOutput(outputStream, System.Text.Encoding.UTF8);
                engine.Runtime.IO.SetErrorOutput(errorStream, System.Text.Encoding.UTF8);

                if (System.IO.Directory.Exists(libPath))
                {
                    engine.SetSearchPaths(new[] { libPath });
                    if (verbose) Debug.Log($"[ScriptRunner] Stdlib path set: {libPath}");
                }
                else if (verbose)
                {
                    Debug.LogWarning($"[ScriptRunner] Stdlib not found at: {libPath}");
                }

                if (api != null)
                {
                    scope.SetVariable(varName, api);
                    if (verbose) Debug.Log($"[ScriptRunner] Injected '{varName}' = {api.GetType().Name} (name={api.name})");
                }

                scope.SetVariable("_agy_check_cancel", cancelCheck);

                engine.Execute(Dedent(SANDBOX_SETUP), scope);
                _inEngineStartup = false;

                // Honor a Stop requested during engine startup before running any player code
                cancelCheck();

                if (verbose) Debug.Log("[ScriptRunner] Sandbox applied — executing player code...");
                _outputQueue.Enqueue(new LogEntry("[IDE] Sandbox ready — executing...", LogType.Log));

                _executingUserCode = true;
                engine.Execute(Dedent(scriptCopy), scope);

                if (!_cancelRequested)
                {
                    _status = ScriptStatus.Completed;
                    if (verbose) Debug.Log("[ScriptRunner] Script finished successfully.");
                    _outputQueue.Enqueue(new LogEntry("[IDE] Script completed successfully.", LogType.Log));
                }
            }
            catch (OperationCanceledException)
            {
                if (_status != ScriptStatus.TimedOut)
                    _status = ScriptStatus.Stopped;
                if (verbose) Debug.Log("[ScriptRunner] Script stopped cleanly.");
                _outputQueue.Enqueue(new LogEntry("[IDE] Script stopped by user.", LogType.Warning));
            }
            catch (ThreadAbortException)
            {
                if (_status != ScriptStatus.TimedOut)
                    _status = ScriptStatus.Stopped;
                if (verbose) Debug.Log("[ScriptRunner] Script stopped by thread abort.");
                _outputQueue.Enqueue(new LogEntry("[IDE] Script stopped by user.", LogType.Warning));
            }
            catch (Exception e)
            {
                // Unwrap cancellation exceptions wrapped by IronPython dynamic dispatch
                if (_cancelRequested || e is OperationCanceledException || e.InnerException is OperationCanceledException)
                {
                    if (_status != ScriptStatus.TimedOut)
                        _status = ScriptStatus.Stopped;
                    _outputQueue.Enqueue(new LogEntry("[IDE] Script stopped by user.", LogType.Warning));
                }
                else
                {
                    string errText;
                    if (engine != null)
                    {
                        try
                        {
                            var ops = engine.GetService<ExceptionOperations>();
                            errText = ops.FormatException(e);
                        }
                        catch
                        {
                            errText = $"{e.Message}\n{e.StackTrace}";
                        }
                    }
                    else
                    {
                        errText = e.Message;
                    }

                    _lastError = errText;
                    _status    = ScriptStatus.Error;
                    Debug.LogError($"[Python Error]\n{errText}");
                    _outputQueue.Enqueue(new LogEntry(errText, LogType.Error));
                }
            }
            finally
            {
                _inEngineStartup   = false;
                _executingUserCode = false;
                _scriptRunning     = false;
                _runStopwatch?.Stop();
            }
        });

        _pythonThread.Name = $"PyBridge_{ActiveDeviceName}";
        _pythonThread.IsBackground = true;
        _pythonThread.Start();
    }

    public void StopScript()
    {
        StopScriptInternal(timedOut: false);
    }

    private void StopScriptInternal(bool timedOut)
    {
        bool wasActive = _scriptRunning || (_pythonThread != null && _pythonThread.IsAlive);

        _cancelRequested  = true;
        _waitingForDevice = null;

        while (_actionQueue.TryDequeue(out _)) { }

        try { _cts?.Cancel(); } catch { }

        if (wasActive)
        {
            _status = timedOut ? ScriptStatus.TimedOut : ScriptStatus.Stopped;

            if (_pythonThread != null && _pythonThread.IsAlive)
            {
                // 1. Cooperative cancellation (sys.settrace + CancellationToken) normally exits in < 50 ms.
                bool joined = _pythonThread.Join(350);

                // 2. Still creating the engine / importing stdlib? Never abort mid-import (native Mono crash);
                //    the thread re-checks cancellation right after sandbox setup and exits on its own.
                if (!joined && _inEngineStartup)
                    joined = _pythonThread.Join(8000);

                // 3. Last resort only for code stuck inside a non-cooperative native/CLR call.
                if (!joined && !_inEngineStartup)
                {
                    try { _pythonThread.Abort(); } catch { }
                    _pythonThread.Join(200);
                }
            }

            if (device is RobotController rc && rc != null)
            {
                if (rc.Motor != null && rc.Motor.IsBusy)
                    rc.Motor.CancelMotion(snapToCurrentCell: true);
                if (rc.TraceLogger != null && rc.TraceLogger.IsRecording)
                    rc.TraceLogger.CloseSession(timedOut ? "ScriptTimedOut" : "ScriptStopped");
            }

            _scriptRunning = false;
            _runStopwatch?.Stop();
            _outputQueue.Enqueue(new LogEntry(
                timedOut ? $"[IDE] Timed out after {scriptTimeout}s — stopped." : "[IDE] Script stopped.",
                LogType.Warning));
        }
        else
        {
            _scriptRunning = false;
        }
    }

    private void Update()
    {
        TickMainThread(Time.deltaTime);
    }

    /// <summary>
    /// Zero-GC main-thread pump for Python output draining, timeout enforcement, and
    /// synchronized device action dispatch. Called automatically by Update() in Play Mode,
    /// and directly pumpable in headless Edit-Mode verification suites.
    /// </summary>
    public void TickMainThread(float dt)
    {
        // Drain Python log output to main-thread events + ring buffer
        while (_outputQueue.TryDequeue(out var log))
        {
            if (_recentOutput.Count >= MaxRecentOutput)
                _recentOutput.RemoveAt(0);
            _recentOutput.Add(log);

            OnOutput?.Invoke(log.Message, log.Type);
            OnAnyPythonOutput?.Invoke(this, log.Message, log.Type);
        }

        if (_scriptRunning && scriptTimeout > 0f && _runStopwatch != null &&
            _runStopwatch.Elapsed.TotalSeconds > scriptTimeout)
        {
            Debug.LogWarning($"[ScriptRunner] Script timed out after {scriptTimeout}s — stopped.");
            StopScriptInternal(timedOut: true);
            return;
        }

        // Check in-progress animated step completion
        if (_waitingForDevice != null)
        {
            bool stillAlive = !(_waitingForDevice is UnityEngine.Object uo) || uo != null;
            if (!stillAlive || !_waitingForDevice.IsAnimating)
            {
                _waitingForDevice = null;
                _stepDone.Set();
            }
            else
            {
                return;
            }
        }

        // Drain up to 16 instant non-animating queries/commands within a 1.5ms budget in the SAME frame
        // so Python loops (e.g. surroundings() + move(1)) don't burn 4-5 full render frames between steps.
        const int MaxActionsPerFrame = 16;
        long budgetStartTicks = Stopwatch.GetTimestamp();
        double maxBudgetTicks = Stopwatch.Frequency * 0.0015; // 1.5 ms cap

        for (int processed = 0; processed < MaxActionsPerFrame; processed++)
        {
            if (!_actionQueue.TryDequeue(out var action))
            {
                // If Python just woke from _stepDone.Set(), yield briefly (up to 0.35ms) once so its
                // immediate follow-up query (e.g. LastStepSucceeded or next Move) runs this same frame.
                if (processed > 0 || (_scriptRunning && _executingUserCode && _waitingForDevice == null))
                {
                    var spin = new SpinWait();
                    while (!_actionQueue.TryDequeue(out action) &&
                           (Stopwatch.GetTimestamp() - budgetStartTicks) < maxBudgetTicks * 0.35)
                    {
                        spin.SpinOnce();
                    }
                }

                if (action == null) break;
            }

            _lastActionException = null;
            try
            {
                action.Invoke();
                _totalActionsExecuted++;
            }
            catch (Exception ex)
            {
                _lastActionException = ex;
                _waitingForDevice = null;
                _stepDone.Set();
                return;
            }

            if (device is IScriptableDevice sd && sd.IsAnimating)
            {
                _waitingForDevice = sd;
                return;
            }

            _stepDone.Set();

            if ((Stopwatch.GetTimestamp() - budgetStartTicks) >= maxBudgetTicks)
                break;
        }

        // Flush/close trace cleanly once a script naturally completes or errors
        if (!_scriptRunning && _waitingForDevice == null &&
            (_status == ScriptStatus.Completed || _status == ScriptStatus.Error) &&
            device is RobotController rcDone && rcDone != null &&
            rcDone.TraceLogger != null && rcDone.TraceLogger.IsRecording)
        {
            if (_status == ScriptStatus.Error && !string.IsNullOrEmpty(_lastError))
                rcDone.TraceLogger.LogEvent("PythonError", _lastError.Split('\n')[0]);
            rcDone.TraceLogger.CloseSession(_status.ToString());
        }
    }

    public void EnqueueAndWait(Action action)
    {
        var ct = _cts != null ? _cts.Token : CancellationToken.None;
        ct.ThrowIfCancellationRequested();

        _stepDone.Reset();
        _actionQueue.Enqueue(action);
        _stepDone.Wait(ct);

        if (_lastActionException != null)
        {
            var ex = _lastActionException;
            _lastActionException = null;
            throw ex;
        }
    }

    public T EnqueueAndWait<T>(Func<T> action)
    {
        var ct = _cts != null ? _cts.Token : CancellationToken.None;
        ct.ThrowIfCancellationRequested();

        T result = default;
        _stepDone.Reset();
        _actionQueue.Enqueue(() => { result = action(); });
        _stepDone.Wait(ct);

        if (_lastActionException != null)
        {
            var ex = _lastActionException;
            _lastActionException = null;
            throw ex;
        }

        return result;
    }

    private static string Dedent(string code)
    {
        if (string.IsNullOrEmpty(code)) return string.Empty;
        var lines = code.Split('\n');
        int minIndent = int.MaxValue;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            int spaces = line.Length - line.TrimStart(' ', '\t').Length;
            if (spaces < minIndent) minIndent = spaces;
        }
        if (minIndent == int.MaxValue || minIndent == 0) return code;
        var sb = new System.Text.StringBuilder();
        foreach (var line in lines)
            sb.AppendLine(line.Length > minIndent
                ? line.Substring(minIndent)
                : line.TrimStart());
        return sb.ToString();
    }

    private class OutputCaptureStream : System.IO.Stream
    {
        private readonly Action<string> _onWrite;
        public OutputCaptureStream(Action<string> onWrite) => _onWrite = onWrite;

        public override void Write(byte[] buffer, int offset, int count)
        {
            string text = System.Text.Encoding.UTF8
                .GetString(buffer, offset, count)
                .TrimEnd('\n', '\r');
            if (!string.IsNullOrEmpty(text)) _onWrite?.Invoke(text);
        }

        public override bool CanRead  => false;
        public override bool CanSeek  => false;
        public override bool CanWrite => true;
        public override long Length   => 0;
        public override long Position { get; set; }
        public override void Flush()  { }
        public override int  Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, System.IO.SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
    }
}
