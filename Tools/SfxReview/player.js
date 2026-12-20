'use strict';
const $ = id => document.getElementById(id);
const rate = 48000;
const storageKey = 'slainte.sfx.review.20261217.v1';
const pad = n => String(n).padStart(2, '0');

// First and last non-zero stereo frames measured in the December 17 captures.
// Keep the quiet tail and a short silent guard at both ends, without remastering.
const ranges = [
  ['goodjob', 'Good', 626,67104, 82181,149446, 174405,241670],
  ['midjob', 'Mid', 271697,321374, 353933,403411, 446157,495635],
  ['badjob', 'Bad', 533587,589481, 605254,661156, 687238,743140],
  ['bottle_1', '병 Hover 1', 769163,781320, 797273,810767, 836249,849743],
  ['bottle_2', '병 Hover 2', 873673,890271, 906589,923930, 951709,969050],
  ['return', '잔 수납', 995754,1002043, 1018143,1025840, 1050975,1058672],
  ['ice1', '얼음 1', 1084027,1096592, 1112243,1125326, 1151219,1164302],
  ['ice2', '얼음 2', 1190165,1202617, 1218417,1231057, 1256369,1269009],
  ['ice3', '얼음 3', 1294544,1306791, 1322866,1335441, 1360818,1373393]
];
function clip(file, name, label, detail, first, last) {
  return {file, name, label, detail, first, last, start:Math.max(0,first-480), end:last+1+960};
}
const tails = ranges.map(([id, title, ...frames]) => ({
  id, title, group:'끝부분 확인',
  hint:'마지막 소리가 갑자기 잘리나요? 세 버전을 차례로 듣고 차이가 나는 구간을 메모해 주세요.',
  choices:['자연스러움','원본부터 끊김','Unity에서 끊김','보류'],
  clips:['원본','Unity 단독','인게임'].map((label,i) =>
    clip(0,'sfx_'+id,label,['MP3 디코딩','별도 소스','이벤트 재생'][i],frames[i*2],frames[i*2+1]))
}));
const tasks = [
  {id:'pour', group:'우선 비교', title:'액체 따르기',
   hint:'5초 동안 따르는 소리입니다. 물방울 사이의 공백과 같은 소리가 반복되는 느낌을 비교해 주세요.',
   choices:['A 선호','B 선호','둘 다 수정','보류'],
   clips:[clip(1,'sfx_pour_1–5','A · 기존','간격 재생',1484,237544),
          clip(1,'sfx_pour_3','B · 연속','루프 미리보기',284305,529471)]},
  {id:'garnish', group:'우선 비교', title:'가니쉬 Hover',
   hint:'포인터를 올렸을 때 의도한 소리를 골라 주세요. 문서의 sfx_garni_hover와 같은 파일인지는 아직 확인되지 않았습니다.',
   choices:['A가 맞음','B가 맞음','둘 다 아님','보류'],
   clips:[clip(2,'sfx_hover_grnsh','A · 현재 사용','기본 후보',993,7763),
          clip(2,'sfx_hover_grnsh_2','B · 목록에서 제외','두 번째 후보',33727,47940)]},
  {id:'levels', group:'우선 비교', title:'서빙 평가 음량',
   hint:'같은 음량 설정으로 인게임 평가음 세 개를 들어 보세요. Mid가 다른 평가음에 비해 너무 작게 들리는지 확인해 주세요.',
   choices:['균형 적절','Mid가 작음','기타 조정','보류'],
   clips:tails.slice(0,3).map(t => ({...t.clips[2],label:t.title}))},
  ...tails,
  {id:'hose', group:'연속 재생 확인', title:'얼음 호스',
   hint:'실제 호스에서 얼음 10개를 생성한 녹음입니다. 들리지 않거나 유난히 튀는 소리가 있으면 순서를 적어 주세요.',
   choices:['자연스러움','누락처럼 들림','기타 조정','보류'],
   clips:[{...clip(3,'sfx_ice1–3','호스 재생','3.2초 · 10회',13637,153599), start:0}]}
];
// Keep the actual recording duration for both 5-second pours, including the release.
tasks[0].clips[0].start=0;
tasks[0].clips[0].end=268800;
tasks[0].clips[1].start=283200;
tasks[0].clips[1].end=539712;

let review = {}, index = 0, selected = 0;
let ctx, gain, source, token = 0, running = false, position = 0;
let playStart = 0, playLength = 0, startOffset = 0;
const pcm = [];
const task = () => tasks[index];
const current = () => task().clips[selected];
const entry = () => review[task().id] ??= {choice:'',memo:''};
function samples(file) {
  if (!pcm[file]) {
    const decoded = atob(recordings[file]);
    const bytes = new Uint8Array(decoded.length);
    for (let i=0;i<decoded.length;i++) bytes[i]=decoded.charCodeAt(i);
    pcm[file] = new Int16Array(bytes.buffer);
  }
  return pcm[file];
}
function save() {
  try {
    localStorage.setItem(storageKey, JSON.stringify({review,index}));
    $('save').textContent = '자동 저장됨';
  } catch {
    $('save').textContent = '자동 저장 불가 · 결과 저장 필요';
    $('error').textContent = '브라우저 저장소를 쓸 수 없습니다. 창을 닫기 전에 결과를 저장하세요.';
  }
}
function load() {
  try {
    const data=JSON.parse(localStorage.getItem(storageKey));
    if (!data) return;
    for (const t of tasks) {
      const v = data.review?.[t.id];
      if(v && typeof v.memo === 'string') review[t.id]={choice:t.choices.includes(v.choice)?v.choice:'',memo:v.memo};
    }
    if (tasks[data.index] && Number.isInteger(data.index)) index=data.index;
    $('save').textContent='이전 기록 복원됨';
  } catch { $('save').textContent='결과를 파일로 저장하세요'; }
}
function report() {
  const lines=['Slainte · SFX 청취 결과', '녹음 2026-12-17   /   검토 '+new Date().toLocaleString('ko-KR'),''];
  for(const t of tasks) {
    const v=review[t.id];
    lines.push('['+t.title+'] '+(v?.choice || '미판정'),
      t.clips.map(c => c.label+' ('+c.name+')').join(' · '),v?.memo || '메모 없음','');
  }
  return lines.join('\r\n');
}
$('export').onclick=()=>{
  const link=document.createElement('a');
  link.href=URL.createObjectURL(new Blob(['\ufeff',report()],{type:'text/plain;charset=utf-8'}));
  link.download='Slainte-SFX-청취결과.txt';
  document.body.append(link);
  link.click();
  link.remove();
  setTimeout(()=>URL.revokeObjectURL(link.href),5000);
};

function interval(c) {
  const tail=$('end').checked && !$('endLabel').hidden;
  return [tail ? Math.max(c.start,c.last+1-14400) : c.start, c.end];
}
function stop() {
  ++token;
  running=false;
  if (source) {
    source.onended=null;
    source.stop();
    source.disconnect();
    source=null;
  }
  position=0;
  syncPlayer();
}
function bufferFor(c, from, to) {
  const buf=ctx.createBuffer(2,to-from,rate);
  const raw=samples(c.file);
  for(let ch=0;ch<2;ch++) {
    const out=buf.getChannelData(ch);
    for(let i=0;i<out.length;i++) out[i]=raw[(from+i)*2+ch]/32768;
  }
  return buf;
}
async function play(n, sequence=false) {
  stop();
  const id=token;
  running=true;
  try {
    if(!ctx) {
      ctx=new AudioContext();
      gain=ctx.createGain();
      gain.connect(ctx.destination);
    }
    gain.gain.value=Number($('vol').value)/100;
    await ctx.resume();
    if(id!==token) return;
    function step(k, delay) {
      if(id!==token) return;
      selected=k;
      const c=current();
      const [from,to]=interval(c);
      startOffset=from-c.start;
      playLength=to-from;
      position=startOffset;
      const node=source=ctx.createBufferSource();
      node.buffer=bufferFor(c,from,to);
      node.connect(gain);
      node.onended=()=>{
        if(id!==token) return;
        node.disconnect();
        source=null;
        if(sequence && k+1<task().clips.length) step(k+1,.4);
        else if($('loop').checked) step(sequence?0:k,.55);
        else stop();
      };
      playStart=ctx.currentTime+delay;
      node.start(playStart);
      syncPlayer();
    }
    step(n,0);
    function tick() {
      if(id!==token) return;
      position=startOffset+Math.min(playLength,Math.max(0,ctx.currentTime-playStart)*rate);
      draw();
      requestAnimationFrame(tick);
    }
    tick();
  } catch(e) {
    if(id!==token) return;
    stop();
    $('error').textContent='재생 오류 · '+e.message;
  }
}
function draw() {
  const c=current(), audio=samples(c.file), length=c.end-c.start;
  const canvas=$('graph'), ratio=window.devicePixelRatio||1;
  const width=Math.max(1,Math.round(canvas.clientWidth*ratio));
  const height=Math.max(1,Math.round(canvas.clientHeight*ratio));
  if(canvas.width!==width || canvas.height!==height) {
    canvas.width=width;
    canvas.height=height;
  }
  const g=canvas.getContext('2d');
  g.clearRect(0,0,width,height);
  const from=interval(c)[0];
  if(from>c.start) {
    g.fillStyle='#312923';
    const x=(from-c.start)*width/length;
    g.fillRect(x,0,width-x,height);
  }
  const bar=Math.max(2,Math.floor(3*ratio));
  const cursor=position/length*width;
  for(let x=0;x<width;x+=bar) {
    const a=c.start+Math.floor(x*length/width);
    const b=c.start+Math.floor(Math.min(width,x+bar)*length/width);
    let peak=0;
    for(let i=a*2;i<b*2;i++) peak=Math.max(peak,Math.abs(audio[i]));
    const h=Math.max(ratio,peak/32768*height);
    g.fillStyle=x<cursor?'#f6bf70':'#83d8b9';
    g.fillRect(x,(height-h)/2,bar-1,h);
  }
  if(running) {
    g.fillStyle='#ffdda4';
    g.fillRect(cursor,0,ratio,height);
  }
  $('time').textContent=(position/rate).toFixed(2)+' / '+(length/rate).toFixed(2)+' s';
}

function syncPlayer() {
  const btns=$('clips').children;
  for(let i=0;i<btns.length;i++) {
    btns[i].setAttribute('aria-pressed',i===selected);
    btns[i].classList.toggle('playing',i===selected && running);
  }
  $('filename').textContent=current().name+' · '+current().label;
  $('stop').disabled=!running;
  draw();
}
function button(text,action) {
  const b=document.createElement('button');
  b.textContent=text;
  b.onclick=action;
  return b;
}
const nav=[];
function makeList() {
  tasks.forEach((t,i)=>{
    if(t.group!==tasks[i-1]?.group) {
      const h=document.createElement('h2');
      h.textContent=t.group;
      $('list').append(h);
    }
    const b=button(t.title,()=>select(i));
    b.prepend(document.createElement('span'));
    nav.push(b);
    $('list').append(b);
  });
}
function syncVerdicts() {
  let count=0;
  nav.forEach((b,i)=>{
    const choice=review[tasks[i].id]?.choice;
    if(choice) count++;
    b.firstChild.textContent=choice ? (choice==='보류'?'…':'✓') : pad(i+1);
    b.title=choice || '미판정';
    b.classList.toggle('done',!!choice);
    b.setAttribute('aria-current',i===index);
  });
  $('progress').max=tasks.length;
  $('progress').value=count;
  $('count').textContent=count+' / '+tasks.length;
  for(const b of $('verdicts').children) b.setAttribute('aria-pressed',b.textContent===entry().choice);
  $('clear').disabled=!entry().choice;
}
function judge(value) {
  entry().choice=value;
  syncVerdicts();
  save();
}
function select(i) {
  if(i<0 || i>=tasks.length) return;
  stop();
  const changed=index!==i;
  index=i;
  selected=0;
  const t=task();
  $('section').textContent=pad(i+1)+' / '+tasks.length+'　'+t.group;
  $('title').textContent=t.title;
  $('hint').textContent=t.hint;
  $('seq').hidden=t.clips.length===1;
  $('play').textContent=t.clips.length===1?'▶ 재생':'▶ 개별 재생';
  $('endLabel').hidden=t.group!=='끝부분 확인';
  $('clips').replaceChildren(...t.clips.map((c,k)=>{
    const b=button((k+1)+'　'+c.label,()=>play(k));
    const sub=document.createElement('small');
    sub.textContent=c.detail;
    b.append(sub);
    return b;
  }));
  $('verdicts').replaceChildren(...t.choices.map(v=>button(v,()=>judge(v))));
  $('memo').value=entry().memo;
  $('prev').disabled=i===0;
  $('next').textContent=i===tasks.length-1?'처음으로 ↺':'다음 →';
  syncPlayer();
  syncVerdicts();
  if(changed) save();
  if($('list').scrollWidth>$('list').clientWidth) nav[i].scrollIntoView({block:'nearest',inline:'nearest'});
}
function next() { select((index+1)%tasks.length); }
$('prev').onclick=()=>select(index-1);
$('next').onclick=next;
$('seq').onclick=()=>play(0,true);
$('play').onclick=()=>play(selected);
$('stop').onclick=stop;
$('clear').onclick=()=>judge('');
$('end').onchange=stop;
$('vol').oninput=()=>{
  $('pct').textContent=$('vol').value+'%';
  if(gain) gain.gain.value=Number($('vol').value)/100;
};
$('memo').oninput=()=>{
  entry().memo=$('memo').value;
  save();
};
window.addEventListener('keydown',e=>{
  if(e.isComposing || e.altKey || e.ctrlKey || e.metaKey || e.target.matches?.('textarea,input')) return;
  if(e.code==='Space' || e.key==='Escape' || ['1','2','3','ArrowLeft','ArrowRight'].includes(e.key)) {
    e.preventDefault();
    if(e.repeat) return;
    if(e.code==='Space') running?stop():play(selected);
    else if(e.key==='Escape') stop();
    else if(e.key==='ArrowLeft') select(index-1);
    else if(e.key==='ArrowRight') next();
    else if(+e.key<=task().clips.length) play(+e.key-1);
  }
});
window.addEventListener('resize',draw);
window.addEventListener('pagehide',stop);
document.addEventListener('visibilitychange',()=>{if(document.hidden) stop();});
if(recordings.length===4) {
  load();
  makeList();
  select(index);
} else {
  document.querySelector('main').textContent='이 파일은 제작용 템플릿입니다. Unity의 Slainte → 품질 검증 → SFX 청취 비교를 열거나 Logs/Slainte-SFX-20261217/Slainte-SFX-Review.html을 실행하세요.';
}
