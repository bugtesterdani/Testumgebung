import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import {fileURLToPath} from "node:url";
const root = new URL("../../docs/beispiele/werkeransicht/standard/", import.meta.url);
const elements=new Map();
class Element {
  constructor(){this.textContent="";this.value="";this.style={};this.dataset={};this.children=[];}
  append(...items){this.children.push(...items);}
  replaceChildren(...items){this.children=items;}
  addEventListener(name,fn){this["on"+name]=fn;}
  set innerHTML(value){for(const match of value.matchAll(/id="([^"]+)"/g))elements.set(match[1],new Element());}
}
const get=id=>{if(!elements.has(id))elements.set(id,new Element());return elements.get(id);};
const document={readyState:"complete",body:new Element(),createElement:()=>new Element(),getElementById:get};
const errors=[];
const context=vm.createContext({document,window:{},structuredClone,console:{error:e=>errors.push(e)},setInterval:()=>1,clearInterval:()=>{}});
for(const name of ["testumgebung-mock.js","app.js"])vm.runInContext(fs.readFileSync(fileURLToPath(new URL(name,root)),"utf8"),context,{filename:name});
await new Promise(resolve=>setImmediate(resolve));
const api=context.window.testumgebung;
assert.equal(typeof api.getState,"function");
get("mock-data").value='{"auftrag":"DEMO"}';
get("mock-update").onclick();
assert.equal((await api.getState()).data.auftrag,"DEMO");
get("mock-play").onclick();
assert.equal((await api.getState()).live.dutId,"DEMO-001");
get("mock-prompt").onclick();
assert.equal((await api.getState()).prompts.length,1);
assert.equal((await api.answer("mock-1","")).ok,false);
assert.equal((await api.answer("mock-1","SN-001")).ok,true);
get("confirm").onclick();
get("repeat").onclick();
get("abort").onclick();
assert.match(get("mock-log").textContent,/bestaetigt/);
assert.match(get("mock-log").textContent,/abort/);
assert.deepEqual(errors,[]);
console.log("HTML mock: offline UI callbacks, messages, state and prompts passed.");
