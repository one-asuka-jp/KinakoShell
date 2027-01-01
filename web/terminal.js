const t=new Terminal({fontFamily:'Consolas, "MS Gothic", monospace',fontSize:16,cursorBlink:true,scrollback:5000,theme:{background:'#10161e',foreground:'#e2eaf4',cursor:'#ffd391',selectionBackground:'#41556e'}});
const fit=new FitAddon.FitAddon();
t.loadAddon(fit);
t.open(document.getElementById('term'));
const host=window.chrome.webview;
function resize(){fit.fit();host.postMessage({type:'size',cols:t.cols,rows:t.rows});}
new ResizeObserver(resize).observe(document.body);
let pasting=false, live, enterKey=false, composing=false;
t.onResize(({cols,rows})=>live?.screen.resize(cols,rows));
document.addEventListener('compositionstart',()=>{ composing=true; live?.input(''); },true);
document.addEventListener('compositionend',()=>{ composing=false; },true);
t.onKey(({domEvent:e})=>{
 enterKey=e.key==='Enter' && !composing && !e.isComposing && e.keyCode!==229 &&
  !e.altKey && !e.shiftKey && !e.ctrlKey && !e.metaKey;
 queueMicrotask(()=>enterKey=false);
});
t.onData(data=>{
 live?.input(data,enterKey && data==='\r',false,pasting);
 enterKey=false;
 host.postMessage({type:'input',data});
});
t.attachCustomKeyEventHandler(e=>{
 const copy=e.ctrlKey&&e.shiftKey&&e.code==='KeyC';
 const paste=(e.ctrlKey&&e.code==='KeyV')||(!e.ctrlKey&&e.shiftKey&&e.code==='Insert');
 if(!e.altKey&&!e.metaKey&&!e.isComposing&&(copy||paste)){
  e.preventDefault();
  if(e.type==='keydown'&&!e.repeat)host.postMessage(copy?{type:'copy',data:t.getSelection()}:{type:'paste'});
  return false;
 }
 return true;
});
document.addEventListener('paste',e=>{e.preventDefault();e.stopImmediatePropagation();host.postMessage({type:'paste'});},true);
host.addEventListener('message',({data:m})=>{
 if(m.type==='reset'){t.reset();t.clear();resize();t.focus();}
 if(m.type==='paste'){
  pasting=true;
  try { t.paste(m.data); } finally { pasting=false; }
 }
 const initial=m.type==='liveStart' || m.type==='reviewStart';
 if(initial || m.type==='liveReset' || m.type==='reviewReset'){
  const review=m.type==='reviewReset' || m.type==='reviewStart';
  // Confirmed review-to-live transitions start with an empty public buffer.
  const previousFull = live && !live.review;
  const protectedInput = live?.mode;
  const editing = protectedInput === 'auto' && !live.waiting;
  live?.dispose();
  live=m.data ? new LiveScreen(m.data,t,host,review) : null;
  if(initial && live)live.seed();
  if(live && !review && previousFull && protectedInput)live.state('hold');
  if(live && review && editing)live.state('auto');
 }
 if(m.type==='liveInsert')live?.input(m.data,false,true);
 if(m.type==='liveHold')live?.state('hold');
 if(m.type==='liveResume')live?.reset();
 if(m.type==='out'){ t.write(m.data); live?.write(m.data); }
});
document.getElementById("term").addEventListener("mousedown",()=>t.focus()); resize();

// Read rendered cells only. Never include scrollback outside the viewport by default.
function shareSnapshot() {
 const selected = t.hasSelection();
 let text = '';
 if (selected) {
  text = t.getSelection();
 } else {
  const buffer = t.buffer.active;
  for (let i = 0; i < t.rows; i++) {
   const line = buffer.getLine(buffer.viewportY + i);
   if (!line) break;
   if (i && !line.isWrapped) text += '\n';
   text += line.translateToString(true);
  }
 }
 return {selected, text: text.replace(/\r?\n/g, '\r\n').trimEnd()};
}
