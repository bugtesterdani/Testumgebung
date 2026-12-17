/* Browser-only development helper. Never imported into a project. */
(() => {
"use strict";
if (window.chrome?.webview || window.testumgebung) return;
const listeners={update:new Set(),live:new Set(),prompt:new Set()};
const state={data:{},live:null,prompts:[],traces:null};
const sent=[];
const emit=(kind,value)=>{for(const cb of listeners[kind])cb(value);};
const subscribe=(kind,cb)=>{listeners[kind].add(cb);return()=>listeners[kind].delete(cb);};
let options={};
const log=(type,payload)=>{sent.push({type,payload});if(sent.length>100)sent.shift();const output=document.getElementById("mock-log");if(output)output.textContent=JSON.stringify(sent,null,2);};
window.testumgebung=Object.freeze({
 ready(o={}){options=o;},onUpdate:cb=>subscribe("update",cb),onLive:cb=>subscribe("live",cb),onPrompt:cb=>subscribe("prompt",cb),
 getState:async()=>structuredClone(state),
 send:(type,payload)=>log(type,payload),requestAbort:()=>log("abort",{}),
 answer:async(id,value)=>{const p=state.prompts.find(p=>p.id===id);if(!p)return{ok:false,fehler:"Dialog nicht mehr offen"};if(p.required&&(value===null||value===""))return{ok:false,fehler:"Pflichteingabe fehlt"};log("answer",{id,value});state.prompts=state.prompts.filter(p=>p.id!==id);emit("prompt",state.prompts);return{ok:true,fehler:null};}
});
function install(){
const panel=document.createElement("details");panel.style.cssText="position:fixed;bottom:0;right:0;max-width:min(38rem,95vw);max-height:70vh;overflow:auto;background:#fff;color:#15232b;padding:12px;border:2px solid #536a7b;z-index:10000";
panel.innerHTML='<summary>Entwickler-Vorschau · Mock</summary><p>Nur Browser, keine Geräte.</p><button id="mock-play">Live-Beispiel abspielen</button> <input id="mock-file" type="file" accept=".json"><p><label>Daten <textarea id="mock-data">{"auftrag":"DEMO"}</textarea></label> <button id="mock-update">Aktualisieren</button></p><button id="mock-prompt">Dialog auslösen</button><pre id="mock-log"></pre>';
document.body.append(panel);
const get=id=>document.getElementById(id);
let samples=[{dutId:"DEMO-001",dutNumber:1,step:"Sichtprüfung",rating:"NRESULT",status:"Simulation",measurements:[{name:"Spannung",value:"12,0",unit:"V",limits:"11–13",rating:"PASS"}]},{dutId:"DEMO-001",dutNumber:1,step:"Prüfung abgeschlossen",rating:"PASS",measurements:[]}];
get("mock-file").onchange=async e=>{try{const data=JSON.parse(await e.target.files[0].text());if(!Array.isArray(data))throw Error("JSON-Liste erwartet");samples=data;}catch(e){log("preview-error",String(e));}};
let timer;
get("mock-play").onclick=()=>{clearInterval(timer);let i=0;const next=()=>{if(i>=samples.length){clearInterval(timer);return;}state.live=samples[i++];if(state.live.traces)state.traces=state.live.traces;emit("live",state.live);};next();timer=setInterval(next,1000);};
get("mock-update").onclick=()=>{try{state.data=JSON.parse(get("mock-data").value);emit("update",state.data);}catch(e){log("preview-error",String(e));}};
get("mock-prompt").onclick=()=>{if(!options.prompts){log("native-prompt","Seite hat prompts nicht aktiviert");return;}state.prompts=[{id:"mock-1",title:"Beispieldialog",text:"Seriennummer eingeben",kind:"Input",required:true,input:""}];emit("prompt",state.prompts);};
}
if(document.readyState==="loading")document.addEventListener("DOMContentLoaded",install,{once:true});else install();
})();