using Testumgebung.Desktop;

// Intentionally no using/Dispose: verifies cleanup at real CLR process exit.
var hook = new EscapeKeyHook();
hook.Start();
if (!hook.IsRunning) return 1;
Console.WriteLine("hook-ready");
return 0;
