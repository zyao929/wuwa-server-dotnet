using Wuwa;

if (Environment.GetEnvironmentVariable("WUWA_SELFTEST_SEQ") == "1")
    return SeqWindowSelfTest.Run();
if (Environment.GetEnvironmentVariable("WUWA_SELFTEST_WIRE") == "1")
    return WireCrcSelfTest.Run();
if (Environment.GetEnvironmentVariable("WUWA_SELFTEST_V4") == "1")
    return V4SelfTest.Run();

var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
AppDomain.CurrentDomain.ProcessExit += (_, _) => cts.Cancel();

GameRuntime rt;
try
{
    rt = new GameRuntime();
    rt.Start();
}
catch (Exception e)
{
    Log.Error($"[boot] fatal: {e}");
    return 1;
}

try
{
    if (Environment.GetEnvironmentVariable("WUWA_NO_HTTP") == "1")
    {
        await Task.Delay(Timeout.Infinite, cts.Token);
    }
    else
    {
        await LoginHttpServer.RunAsync(rt, cts.Token);
    }
}
catch (OperationCanceledException) { }
catch (Exception e)
{
    Log.Error($"[fatal] {e}");
    return 1;
}
finally
{
    rt.Stop();
}
return 0;
