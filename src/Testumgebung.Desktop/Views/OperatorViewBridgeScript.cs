namespace Testumgebung.Desktop.Views;

internal static class OperatorViewBridgeScript
{
    internal const string Source = """
        (() => {
          if (window.testumgebung) return;
          const callbacks = { update: new Set(), live: new Set(), prompt: new Set() };
          const pending = new Map();
          let sequence = 0;
          const send = (kind, fields = {}) => chrome.webview.postMessage({v: 1, kind, ...fields});
          const subscribe = (kind, cb) => {
            if (typeof cb !== "function") throw new TypeError("Callback erwartet");
            callbacks[kind].add(cb);
            return () => callbacks[kind].delete(cb);
          };
          const call = (kind, fields = {}) => new Promise((resolve, reject) => {
            const id = String(++sequence);
            const timeout = setTimeout(() => { pending.delete(id); reject(new Error("Antwortzeit überschritten")); }, 5000);
            pending.set(id, { resolve, timeout });
            send(kind, { ...fields, id });
          });
          chrome.webview.addEventListener("message", e => {
            const m = e.data;
            if (!m || m.v !== 1) return;
            if (m.kind === "reply") {
              const p = pending.get(m.id);
              if (p) { pending.delete(m.id); clearTimeout(p.timeout); p.resolve(m.data); }
              return;
            }
            const listeners = callbacks[m.kind];
            if (listeners) for (const cb of listeners) {
              try { cb(m.data); } catch (error) { console.error(error); }
            }
          });
          const api = {
            ready: options => send("ready", { prompts: options?.prompts === true, traces: options?.traces === true }),
            onUpdate: cb => subscribe("update", cb),
            onLive: cb => subscribe("live", cb),
            onPrompt: cb => subscribe("prompt", cb),
            answer: (promptId, value) => call("answer", { promptId, value }),
            send: (type, payload) => send("send", { type, payload }),
            getState: () => call("getState"),
            requestAbort: () => send("abort")
          };
          Object.defineProperty(window, "testumgebung", { value: Object.freeze(api), writable: false, configurable: false });
        })();
        """;
}
