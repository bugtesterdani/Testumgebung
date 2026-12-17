(() => {
"use strict";
const api = window.testumgebung;
const byId = id => document.getElementById(id);
const show = (id, value) => { byId(id).textContent = value ?? "—"; };
if (!api) { show("status", "Keine Brücke verfügbar. Export mit Vorschau verwenden."); return; }
function update(data) { show("data", JSON.stringify(data ?? {}, null, 2)); }
function live(snapshot) {
  if (!snapshot) return;
  show("dut", "Prüfling " + (snapshot.dutId ?? "—") + " · #" + (snapshot.dutNumber ?? "—"));
  show("rating", snapshot.rating); byId("rating").dataset.rating = snapshot.rating ?? "";
  show("step", snapshot.step ?? "Bereit"); show("path", snapshot.path); show("status", snapshot.status ?? snapshot.state);
  byId("measurements").replaceChildren(...(snapshot.measurements ?? []).map(row => {
    const tr = document.createElement("tr");
    for (const value of [row.name,row.value,row.unit,row.limits,row.rating]) { const td = document.createElement("td"); td.textContent = value ?? "—"; tr.append(td); }
    return tr;
  }));
  if (snapshot.traces) show("traces", snapshot.traces.map(c => c.channel + ": " + c.totalSamples + " Samples").join(", ") || "Keine Kurve");
}
function prompts(items) {
  byId("prompts").replaceChildren(...(items ?? []).map(p => {
    const box = document.createElement("div"); box.className = "prompt";
    const title = document.createElement("h2"); title.textContent = p.title;
    const label = document.createElement("label"); label.textContent = p.text + (p.unit ? " (" + p.unit + ")" : "");
    box.append(title,label);
    if (p.image) { const image=document.createElement("img"); image.src=p.image; image.alt=p.text; box.append(image); }
    const input = document.createElement(p.kind === "Choice" ? "select" : "input");
    input.id = "answer-" + p.id; label.htmlFor = input.id;
    if (p.kind === "Choice") for (const choice of p.choices ?? []) { const option=document.createElement("option"); option.value=choice; option.textContent=choice; input.append(option); }
    if (p.kind === "Input") input.value=p.input ?? "";
    const takesValue = p.kind === "Input" || p.kind === "Choice";
    if (takesValue) box.append(input);
    const error = document.createElement("p"); error.className="error"; error.textContent=p.error ?? "";
    const button=document.createElement("button"); button.textContent="Antwort bestätigen";
    button.addEventListener("click", async () => { try { const result=await api.answer(p.id,takesValue?input.value:true); error.textContent=result.ok?"":result.fehler; } catch(e) { error.textContent=String(e); } });
    box.append(button,error); return box;
  }));
}
api.onUpdate(update); api.onLive(live); api.onPrompt(prompts);
window.testumgebung.ready({prompts:true,traces:true});
api.getState().then(state => {update(state.data);live(state.live);prompts(state.prompts);}).catch(e => show("status",String(e)));
byId("confirm").onclick=()=>api.send("bestaetigt",{ok:true});
byId("repeat").onclick=()=>api.send("wiederholen",{});
byId("abort").onclick=()=>api.requestAbort();
})();