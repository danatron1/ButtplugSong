using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ButtplugSong.Network;

public class ButtplugRawClient
{
    private ClientWebSocket _ws;
    private int _msgIdCounter;
    private int _generation;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JToken>> _pending = new();
    private readonly Action<string> _log;
    private CancellationTokenSource _cts;

    public event Action<ButtplugDevice> DeviceAdded;
    public event Action<ButtplugDevice> DeviceRemoved;
    public event Action ServerDisconnect;
    public event Action<string> ErrorReceived;

    public bool Connected => _ws != null && _ws.State == WebSocketState.Open;
    public List<ButtplugDevice> Devices { get; } = new();

    public ButtplugRawClient(Action<string> log)
    {
        _log = log;
    }

    public async Task ConnectAsync(string address, int port)
    {
        //a retry can land here while the old socket is open - close it or the old loop reads the new socket too
        if (_ws != null) CloseSocket();

        _ws = new ClientWebSocket();
        _cts = new CancellationTokenSource();

        await ConnectSocketAsync(address, port);

        _ = StartReceiveLoop();

        int id = NextId();
        var tcs = RegisterPending(id);
        Send(id, "RequestServerInfo", new JObject
        {
            ["ClientName"] = "ButtplugSong",
            ["MessageVersion"] = 3,
        });

        var timeoutTask = Task.Delay(5000);
        var result = await Task.WhenAny(tcs.Task, timeoutTask);
        if (result == timeoutTask)
        {
            //without this the half-open socket leaks on the next retry
            CloseSocket();
            throw new TimeoutException("Handshake timeout");
        }
    }

    //localhost can resolve to ::1 while intiface only listens on ipv4 - retry once on plain loopback
    private async Task ConnectSocketAsync(string address, int port)
    {
        try
        {
            await _ws.ConnectAsync(new Uri($"ws://{address}:{port}/buttplug"), _cts.Token);
        }
        catch (Exception) when (address.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            try { _ws.Dispose(); } catch { }
            _ws = new ClientWebSocket();
            await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/buttplug"), _cts.Token);
        }
    }

    public void Disconnect() => CloseSocket();

    //local teardown - callers that close on purpose report it themselves, ServerDisconnect is for drops
    //we didn't ask for. The generation bump keeps any loop still on the old socket quiet.
    private void CloseSocket()
    {
        _generation++;
        var ws = _ws;
        var cts = _cts;
        _ws = null;
        _cts = null;
        try { cts?.Cancel(); } catch (Exception ex) { _log($"Cancel during disconnect failed: {ex.Message}"); }
        //abort rather than CloseAsync().Wait() - waiting on the close handshake froze the main thread for up to a second per reconnect
        try { ws?.Abort(); } catch (Exception ex) { _log($"Socket abort during disconnect failed: {ex.Message}"); }
        try { ws?.Dispose(); } catch (Exception ex) { _log($"Socket dispose during disconnect failed: {ex.Message}"); }
        Devices.Clear();
        _pending.Clear();
    }

    public void StartScanning() => Send("StartScanning");

    public void StopScanning() => Send("StopScanning");

    public void RequestDeviceList() => Send("RequestDeviceList");

    public void SendScalar(uint deviceIndex, double value, string actuatorType, int actuatorIndex = 0)
        => SendScalarAll(deviceIndex, value, new[] { (actuatorIndex, actuatorType) });

    public void SendScalarAll(uint deviceIndex, double value, IEnumerable<(int index, string actuatorType)> actuators)
    {
        var scalars = new JArray(actuators.Select(a => new JObject
        {
            ["Index"] = a.index,
            ["Scalar"] = value,
            ["ActuatorType"] = a.actuatorType,
        }));

        if (scalars.Count == 0) return;

        Send("ScalarCmd", new JObject
        {
            ["DeviceIndex"] = deviceIndex,
            ["Scalars"] = scalars,
        });
    }

    public void SendRotate(uint deviceIndex, double speed, bool clockwise, int actuatorIndex = 0)
        => Send("RotateCmd", new JObject
        {
            ["DeviceIndex"] = deviceIndex,
            ["Rotations"] = new JArray(new JObject
            {
                ["Index"] = actuatorIndex,
                ["Speed"] = speed,
                ["Clockwise"] = clockwise,
            }),
        });

    public void SendLinear(uint deviceIndex, uint durationMs, double position, int actuatorIndex = 0)
        => Send("LinearCmd", new JObject
        {
            ["DeviceIndex"] = deviceIndex,
            ["Vectors"] = new JArray(new JObject
            {
                ["Index"] = actuatorIndex,
                ["Duration"] = durationMs,
                ["Position"] = position,
            }),
        });

    public void SendStop(uint deviceIndex) => Send("StopDeviceCmd", new JObject { ["DeviceIndex"] = deviceIndex });

    //every message is a JSON array holding one object keyed by the command name, plus an Id the server echoes back
    private void Send(string command, JObject? fields = null) => Send(NextId(), command, fields);

    //request/reply commands use this so the pending response is registered before the packet leaves
    private void Send(int id, string command, JObject? fields = null)
    {
        fields ??= new JObject();
        fields["Id"] = id;
        var message = new JArray { new JObject { [command] = fields } };
        _ = SendAsync(message.ToString(Newtonsoft.Json.Formatting.None));
    }

    public Task<double?> ReadBatteryAsync(uint deviceIndex)
    {
        int id = NextId();
        var tcs = RegisterPending(id);

        Send(id, "SensorReadCmd", new JObject
        {
            ["DeviceIndex"] = deviceIndex,
            ["SensorIndex"] = 0,
            ["SensorType"] = "Battery",
        });

        Task.Delay(3000).ContinueWith(_ =>
        {
            _pending.TryRemove(id, out TaskCompletionSource<JToken>? _);
            tcs.TrySetResult(null!);
        });

        return tcs.Task.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                _log($"Battery read for device {deviceIndex} faulted: {t.Exception?.GetBaseException().Message}");
                return (double?)null;
            }
            if (t.Result == null)
            {
                _log($"Battery read for device {deviceIndex} timed out (no SensorReading reply within 3s)");
                return (double?)null;
            }
            try
            {
                _log($"Battery raw response for device {deviceIndex}: {t.Result.ToString(Newtonsoft.Json.Formatting.None)}");
                var data = t.Result["Data"];
                if (data == null) { _log("Battery: no 'Data' field in response"); return (double?)null; }
                if (!data.HasValues) { _log("Battery: 'Data' field empty"); return (double?)null; }
                var first = data[0];
                if (first == null) { _log("Battery: 'Data' entry was null"); return (double?)null; }
                //servers return either [n] or [[n]]; some send 0..1 floats, others 0..100 ints.
                var sample = first.Type == JTokenType.Array ? first[0] : first;
                if (sample == null) { _log("Battery: 'Data' array was empty"); return (double?)null; }
                double val = sample.Value<double>();
                if (val <= 1.0) val *= 100.0;
                _log($"Battery read: {val}%");
                return (double?)val;
            }
            catch (Exception ex) { _log($"Battery parse error: {ex.Message} — raw: {t.Result}"); }
            return (double?)null;
        });
    }

    //task, not async void - exceptions here should reach the log instead of killing the game
    private async Task StartReceiveLoop()
    {
        //hold the socket this loop belongs to; reconnects replace _ws
        var ws = _ws;
        var cts = _cts;
        int generation = _generation;
        if (ws == null || cts == null) return;

        var buffer = new byte[8192];
        var messageBuffer = new StringBuilder();
        try
        {
            while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _log($"WS receive error: {ex.Message}");
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Close) break;

                messageBuffer.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));

                if (result.EndOfMessage)
                {
                    string msg = messageBuffer.ToString();
                    messageBuffer.Clear();
                    try { HandleMessage(msg); }
                    catch (Exception ex) { _log($"Message handle error: {ex.Message}"); }
                }
            }
        }
        catch (Exception ex)
        {
            _log($"Receive loop ended: {ex.Message}");
        }

        // Report only a drop we did not ask for. A deliberate CloseSocket bumps the generation, and a
        // replacement socket bumps it too, so stale loops do not clear the new connection's devices.
        if (generation == _generation)
        {
            Devices.Clear();
            ServerDisconnect?.Invoke();
        }
    }

    private async Task SendAsync(string msg)
    {
        if (_ws == null || _ws.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(msg);
        try
        {
            await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log($"WS send error: {ex.Message}");
        }
    }

    private void HandleMessage(string raw)
    {
        JArray messages;
        try { messages = JArray.Parse(raw); }
        catch (Exception ex)
        {
            _log($"JSON parse error: {ex.Message}");
            return;
        }

        foreach (JObject wrapper in messages)
        {
            var prop = wrapper.Properties().FirstOrDefault();
            if (prop == null) continue;

            string msgType = prop.Name;
            JObject? body = prop.Value as JObject;
            if (body == null) continue;

            int msgId = body.Value<int?>("Id") ?? -1;

            switch (msgType)
            {
                case "ServerInfo":
                    ResolvePending(msgId, body);
                    break;

                case "Ok":
                    ResolvePending(msgId, body);
                    break;

                case "Error":
                    string errMsg = body.Value<string>("ErrorMessage") ?? "Unknown error";
                    ResolvePending(msgId, null);
                    ErrorReceived?.Invoke(errMsg);
                    break;

                case "DeviceAdded":
                    HandleDeviceAdded(body);
                    break;

                case "DeviceRemoved":
                    HandleDeviceRemoved(body);
                    break;

                case "DeviceList":
                    HandleDeviceList(body);
                    break;

                case "SensorReading":
                    ResolvePending(msgId, body);
                    break;

                case "ScanningFinished":
                    // Auto-restart scanning so disconnected devices can reconnect
                    StartScanning();
                    break;
            }
        }
    }

    private void HandleDeviceAdded(JObject body)
    {
        var device = ParseDevice(body);
        if (device == null) return;
        // Suppress the event when this index is already known — server sometimes re-announces
        // (e.g. a DeviceList reply landing after a DeviceAdded notification for the same device).
        bool alreadyKnown = Devices.Any(d => d.Index == device.Index);
        Devices.RemoveAll(d => d.Index == device.Index);
        Devices.Add(device);
        if (!alreadyKnown) DeviceAdded?.Invoke(device);
    }

    private void HandleDeviceRemoved(JObject body)
    {
        uint devIdx = body.Value<uint>("DeviceIndex");
        var dev = Devices.FirstOrDefault(d => d.Index == devIdx);
        if (dev != null)
        {
            Devices.Remove(dev);
            DeviceRemoved?.Invoke(dev);
            // Re-start scanning so the device can reconnect
            StartScanning();
        }
    }

    private void HandleDeviceList(JObject body)
    {
        var devicesArray = body["Devices"] as JArray;
        if (devicesArray == null) return;
        foreach (JObject devObj in devicesArray)
        {
            var device = ParseDevice(devObj);
            if (device == null) continue;
            bool alreadyKnown = Devices.Any(d => d.Index == device.Index);
            Devices.RemoveAll(d => d.Index == device.Index);
            Devices.Add(device);
            if (!alreadyKnown) DeviceAdded?.Invoke(device);
        }
    }

    private ButtplugDevice ParseDevice(JObject body)
    {
        try
        {
            uint index = body.Value<uint>("DeviceIndex");
            string name = body.Value<string>("DeviceName") ?? "Unknown";

            var features = new List<DeviceFeature>();
            var msgs = body["DeviceMessages"] as JObject;

            if (msgs != null)
            {
                var scalarCmd = msgs["ScalarCmd"] as JArray;
                if (scalarCmd != null)
                {
                    for (int i = 0; i < scalarCmd.Count; i++)
                    {
                        var entry = scalarCmd[i] as JObject;
                        string actType = entry?.Value<string>("ActuatorType") ?? "Vibrate";
                        int stepCount = entry?.Value<int?>("StepCount") ?? 20;
                        features.Add(new DeviceFeature("ScalarCmd", actType, i, stepCount));
                    }
                }

                var rotateCmd = msgs["RotateCmd"] as JArray;
                if (rotateCmd != null)
                {
                    for (int i = 0; i < rotateCmd.Count; i++)
                    {
                        var entry = rotateCmd[i] as JObject;
                        int stepCount = entry?.Value<int?>("StepCount") ?? 20;
                        features.Add(new DeviceFeature("RotateCmd", "Rotate", i, stepCount));
                    }
                }

                var linearCmd = msgs["LinearCmd"] as JArray;
                if (linearCmd != null)
                {
                    for (int i = 0; i < linearCmd.Count; i++)
                    {
                        var entry = linearCmd[i] as JObject;
                        int stepCount = entry?.Value<int?>("StepCount") ?? 100;
                        features.Add(new DeviceFeature("LinearCmd", "Position", i, stepCount));
                    }
                }
            }

            bool hasBattery = HasBatteryCapability(msgs);
            _log($"Device {name}: features={features.Count}, hasBattery={hasBattery}, features=[{string.Join(',', features.Select(x => x.ActuatorType.ToString()))}]");
            return new ButtplugDevice(name, index, features, hasBattery, this);
        }
        catch (Exception ex)
        {
            _log($"Failed to parse device: {ex.Message}");
            return null;
        }
    }

    private bool HasBatteryCapability(JObject? msgs)
    {
        if (msgs == null) return false;
        var sensorRead = msgs["SensorReadCmd"];
        if (sensorRead == null) return false;
        var arr = sensorRead as JArray;
        if (arr != null)
        {
            foreach (JObject? sensor in arr)
            {
                if (sensor == null) continue;
                string? sType = sensor.Value<string>("SensorType");
                if (sType == "Battery") return true;
            }
        }
        return false;
    }

    private void ResolvePending(int msgId, JToken? body)
    {
        if (msgId >= 0 && _pending.TryRemove(msgId, out var tcs))
            tcs.TrySetResult(body!);
    }

    private int NextId() => Interlocked.Increment(ref _msgIdCounter);

    private TaskCompletionSource<JToken> RegisterPending(int id)
    {
        var tcs = new TaskCompletionSource<JToken>();
        _pending[id] = tcs;
        return tcs;
    }
}
