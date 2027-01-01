// A separate renderer has no access to pre-share scrollback or local selections.
class LiveScreen {
 constructor(id, terminal, channel, review=false) {
  this.review = review;
  this.id = id;
  this.source = terminal;
  this.channel = channel;
  this.reset();
  this.timer = setInterval(() => this.publish(), 150);
 }
 // Seed once from the current screen, ignoring selections and older scrollback.
 seed() {
  const b = this.source.buffer.active;
  const rows = [];
  for (let i=0; i<this.source.rows; i++) {
   const line = b.getLine(b.baseY+i);
   if (i && !line?.isWrapped) rows.push('\r\n');
   const wrapped = b.getLine(b.baseY+i+1)?.isWrapped;
   rows.push(line?.translateToString(!wrapped) ?? '');
  }
  const cursor = b.cursorY;
  const col = b.cursorX;
  const position = '\x1b['+(cursor+1)+';'+(col+1)+'H';
  this.write(rows.join('') + position);
 }
 dispose() {
  clearInterval(this.timer);
  this.screen.dispose();
 }
 reset() {
  this.screen?.dispose();
  this.screen = new Terminal({cols:this.source.cols, rows:this.source.rows, scrollback:2000});
  this.dirty = this.waiting = this.cancel = false;
  this.ready = 0;
  this.discardEdit = false;
  this.multiline = false;
  this.edit = 0;
  this.renderedRow = 0;
  this.state('');
 }
 state(data) {
  if (this.mode === data) return;
  this.mode = data;
  if (this.review) return;
  this.channel.postMessage({type:'liveState',id:this.id,data});
 }
 input(data, enter=false, direct=false, paste=false) {
  if (this.mode === 'hold') return;
  if (enter) {
   if (this.mode) this.waiting = true;
   return;
  }
  // Terminal-generated cursor and device reports are not command edits.
  if (/^\x1b\[(?:\d+;\d+R|[?>]?[\d;]*c)$/.test(data)) return;
  if (this.cancel && !this.review) return this.state('hold');
  this.edit++;
  this.ready = 0;
  this.cancel = !direct && data === '\x03';
  if (paste && /[\r\n]/.test(data) && !data.includes('\x12')) {
   // In bracketed paste the embedded newlines are editor text, not submission.
   this.multiline = true;
   this.waiting = /[\r\n]$/.test(data) && !data.startsWith('\x1b[200~');
   this.state('auto');
   return;
  }
  this.waiting = this.cancel;
  this.state(!this.review && /[\r\n\x12]/.test(data) ? 'hold' : 'auto');
 }
 write(data) {
  const screen = this.screen, edit = this.edit;
  let submitted = false;
  if (this.mode === 'hold') return;
  if (data.includes('\n') && this.mode && !this.ready && (!this.multiline || this.waiting)) {
   if (!this.waiting) {
    // Redraws during editing may include a newline. Drop the draft on submission.
    // Discard potentially transient search results instead of latching a hold.
    this.discardEdit = true;
    return;
   }
   if (this.cancel || this.discardEdit) {
    // Never publish a canceled command, even if the shell left it on screen.
    this.reset();
    this.write(data.slice(data.indexOf('\n') + 1));
    return;
   }
   submitted = true;
   this.ready = Infinity;
  }
  // ConPTY may position the cursor on the next row without sending LF.
  const positioned = this.mode === 'auto' && this.waiting && !this.ready &&
   !this.cancel && !this.discardEdit && /\x1b\[[\d;]*[BEHfd]/.test(data);
  screen.write(data, () => {
   if (screen !== this.screen) return;
   if (!this.review && screen.buffer.active.type !== 'normal') this.state('hold');
   const buffer = screen.buffer.active;
   const row = buffer.baseY + buffer.cursorY;
   const advanced = positioned && row > this.renderedRow && !this.ready &&
    !buffer.getLine(row)?.isWrapped && !this.discardEdit;
   this.renderedRow = row;
   if ((submitted || advanced) && edit === this.edit) this.ready = performance.now() + 180;
   this.dirty = true;
  });
 }
 publish() {
  if (!this.dirty || this.mode === 'hold') return;
  const b = this.screen.buffer.active;
  if (this.mode) {
   if (!this.ready || performance.now() < this.ready) return;
   const prompt = b.getLine(b.baseY+b.cursorY)?.translateToString(true);
   if (!this.review && /^\s*>{1,2}$/.test(prompt)) return this.state('hold');
   this.ready = 0;
   this.waiting = false;
   this.multiline = false;
   this.state('');
  }
  this.dirty = false;
  const lines = [];
  let size = 0, join = false;
  for (let i=b.length-1; i>=0 && size<48000; i--) {
   const line = b.getLine(i);
   const text = line.translateToString(!join) + (join ? '' : '\n');
   lines.push(text);
   size += text.length;
   join = line.isWrapped;
  }
  let data = lines.reverse().join('').trimEnd();
  if (this.review && data) {
   const line = b.getLine(b.baseY+b.cursorY);
   const before = line?.translateToString(false,0,b.cursorX) ?? '';
   if (before.trimEnd() && data.endsWith(before.trimEnd()))
    data += before.slice(before.trimEnd().length);
  }
  this.channel.postMessage({type:'liveFrame',id:this.id,data,clipped:join || size>=48000});
 }
}
