#nullable enable

/// <summary>
/// Sottomenu e Impostazioni del telecomando (2026-12-26), rifatti con un solo sistema: un foglio dal basso per
/// sottotitoli, audio e sincronia, tastiera, info, opzioni e scelte; Impostazioni con ricerca, indice per argomento
/// e pagine interne. Le voci arrivano dal PC (/api/settings) e sono le stesse della finestra del player.
/// La pagina dei comandi resta quella di PageV2 e PageV3.
/// </summary>
internal sealed partial class RemoteServer
{
    private static string RemoteV4Addon() => """
<style id="v5style">
/* Sottomenu e impostazioni: un solo sistema (foglio dal basso, righe, interruttori, cursori, pulsanti). */
html body #settingsPage#settingsPage.v5set>*:not(.v5){display:none!important}
.v5{--dim:color-mix(in srgb,var(--text) 56%,transparent);--soft:color-mix(in srgb,var(--text) 9%,transparent);--soft2:color-mix(in srgb,var(--text) 16%,transparent);--v5on:var(--text);--v5knob:var(--bg);color:var(--text);font-size:16px;line-height:1.3;-webkit-tap-highlight-color:transparent}
.v5 *{box-sizing:border-box}
.v5 button{font:inherit;color:inherit;background:none;border:0;padding:0;margin:0;text-align:left;cursor:pointer;-webkit-appearance:none;appearance:none;box-shadow:none;border-radius:0;min-height:0}
.v5 button:disabled{opacity:.35;cursor:default}
.v5 button:focus-visible,.v5 input:focus-visible{outline:2px solid var(--text);outline-offset:3px;border-radius:8px}
.v5 h1,.v5 h2,.v5 p{margin:0}
/* Icone: i file del player come maschera, prendono il colore del testo */
.v5 v-i,i.v3ico{display:inline-block;flex:none;width:22px;height:22px;background:currentColor;-webkit-mask:var(--g) center/contain no-repeat;mask:var(--g) center/contain no-repeat}
i.v3ico{width:20px;height:20px}
.v5 v-i.flip{transform:rotate(180deg)}
.v5 .sec{margin:28px 0 4px;font-size:13px;font-weight:600;color:var(--dim)}
.v5 .sec:first-child{margin-top:4px}
.v5 .row{display:flex;align-items:center;gap:14px;width:100%;min-height:56px;padding:9px 0}
.v5 .row .t{flex:1;min-width:0}
.v5 .row .t b{display:block;font-size:16px;font-weight:500;overflow-wrap:anywhere}
.v5 .row .t small{display:block;margin-top:3px;font-size:13px;line-height:1.36;color:var(--dim)}
.v5 .row>v-i{color:var(--dim)}
.v5 button.row:active .t b,.v5 button.row:active .val{opacity:.55}
.v5 .val{display:flex;align-items:center;justify-content:flex-end;gap:5px;max-width:48%;min-width:0;color:var(--dim);font-size:15px;text-align:right}
.v5 .val span{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.v5 .val v-i,.v5 .go v-i{width:16px;height:16px;opacity:.7}
.v5 .pick{color:color-mix(in srgb,var(--text) 74%,transparent)}
.v5 .pick.on{color:var(--text)}
.v5 .pick.on .t b{font-weight:650}
.v5 .pick>v-i{visibility:hidden;color:var(--text)}
.v5 .pick.on>v-i{visibility:visible}
.v5 .sw{position:relative;flex:none;width:48px;height:28px;border-radius:14px!important;background:var(--soft2)!important;transition:background .18s}
.v5 .sw i{position:absolute;top:3px;left:3px;width:22px;height:22px;border-radius:50%;background:color-mix(in srgb,var(--text) 82%,var(--bg));transition:transform .18s,background .18s}
.v5 [aria-checked=true] .sw{background:var(--v5on)!important}
.v5 [aria-checked=true] .sw i{transform:translateX(20px);background:var(--v5knob)}
.v5 .btn{display:inline-flex;align-items:center;justify-content:center;gap:8px;min-height:44px;padding:0 18px;border-radius:22px;background:var(--soft);font-size:15px;font-weight:600;text-align:center;white-space:nowrap}
.v5 .btn:active{background:var(--soft2)}
.v5 .btn.main{background:var(--text);color:var(--bg)}
.v5 .btn.sm{min-height:36px;padding:0 14px;border-radius:18px;font-size:14px}
.v5 .btns{display:flex;gap:10px;margin-top:14px}
.v5 .btns .btn{flex:1;min-width:0}
.v5 .row .btn{flex:none;max-width:54%;white-space:normal;line-height:1.2;padding-top:6px;padding-bottom:6px}
.v5 .row>.val v-i{margin-right:-5px}
.v5 .row>.step:last-child{margin-right:-10px}
.v5 .step{display:flex;align-items:center;flex:none}
.v5 .step button{width:36px;height:44px;display:grid;place-items:center;color:var(--dim)}
.v5 .step span{min-width:52px;max-width:36vw;font-size:15px;text-align:center;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.v5 .slide{padding:9px 0 5px}
.v5 .slide .top{display:flex;align-items:baseline;gap:14px}
.v5 .slide .top b{flex:1;font-weight:500}
.v5 .slide .top output{color:var(--dim);font-size:15px;font-variant-numeric:tabular-nums}
.v5 .slide small{display:block;margin-top:3px;font-size:13px;line-height:1.36;color:var(--dim)}
.v5 input[type=range]{-webkit-appearance:none!important;appearance:none!important;display:block;width:100%!important;height:36px!important;margin:0!important;padding:0!important;background:none!important;touch-action:pan-y}
.v5 input[type=range]::-webkit-slider-runnable-track{height:4px!important;border-radius:2px!important;background:linear-gradient(90deg,var(--text) var(--p,0%),var(--soft2) var(--p,0%))!important}
.v5 input[type=range]::-webkit-slider-thumb{-webkit-appearance:none!important;width:20px!important;height:20px!important;margin-top:-8px!important;border:0!important;border-radius:50%!important;background:var(--text)!important;box-shadow:none!important;opacity:1!important;transform:none!important}
.v5 input[type=range]::-moz-range-track{height:4px;border-radius:2px;background:var(--soft2)}
.v5 input[type=range]::-moz-range-progress{height:4px;border-radius:2px;background:var(--text)}
.v5 input[type=range]::-moz-range-thumb{width:20px;height:20px;border:0;border-radius:50%;background:var(--text)}
.v5 .dots{display:flex;flex-wrap:wrap;gap:14px;padding:4px 3px 12px}
.v5 .dots button{width:32px;height:32px;border-radius:50%!important;box-shadow:inset 0 0 0 1px var(--soft2)}
.v5 .dots button.on{box-shadow:0 0 0 3px var(--bg),0 0 0 5px var(--text)}
.v5 .field{display:block;width:100%;height:50px;padding:0 16px;border:0!important;border-radius:14px!important;background:var(--soft)!important;color:var(--text)!important;font:inherit;font-size:17px!important;outline:0;box-shadow:none!important;-webkit-appearance:none;appearance:none}
.v5 input.field:focus,.v5 input.field:focus-visible{outline:0!important;background:var(--soft2)!important}
.v5 .field::placeholder{color:var(--dim)}
.v5 .note{padding:8px 0 4px;font-size:13px;line-height:1.42;color:var(--dim)}
.v5 .gap{height:14px}
.v5 .empty{padding:28px 0;color:var(--dim);font-size:15px;text-align:center}
.v5q{display:flex;flex-direction:column;align-items:center;padding:clamp(48px,16vh,130px) 24px 24px;text-align:center;color:var(--text)}
.v5q v-i{width:38px;height:38px;color:var(--dim)}
.v5q b{margin-top:18px;font-size:20px;font-weight:650;letter-spacing:-.015em}
.v5q p{max-width:290px;margin:7px 0 20px;color:var(--dim);font-size:15px;line-height:1.42}
/* Coda: il titolo in corso grande, sotto quelli che seguono */
.v5l .now{display:flex;align-items:center;gap:18px;width:100%;padding:10px 0 6px}
.v5l .now .art{width:104px;height:156px;border-radius:10px}
.v5l .now.sq .art{width:128px;height:128px}
.v5l .now .t small{font-size:13px;color:var(--dim)}
.v5l .now .t b{display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden;margin:5px 0 4px;font-size:22px;font-weight:650;letter-spacing:-.02em;line-height:1.16}
.v5l .now .t p{font-size:15px;color:var(--dim)}
.v5l .t{flex:1;min-width:0}
.v5l .art{flex:none;display:grid;place-items:center;overflow:hidden;background:var(--soft);color:var(--dim)}
.v5l .art img{width:100%;height:100%;object-fit:cover;display:block;filter:none!important}
.v5l .top{display:flex;align-items:center;justify-content:space-between;margin:24px 0 4px}
.v5l .top b{font-size:19px;font-weight:650;letter-spacing:-.02em}
.v5l .top button{min-height:44px;color:var(--dim);font-size:15px}
.v5l .q{display:flex;align-items:center}
.v5l .q .go{flex:1;min-width:0;display:flex;align-items:center;gap:14px;min-height:64px;padding:6px 0}
.v5l .q .art{width:52px;height:52px;border-radius:7px}
.v5l .q[data-k=movie] .art{height:76px}
.v5l .q .t b{display:block;font-size:16px;font-weight:500;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.v5l .q .t small{display:block;margin-top:3px;font-size:13px;color:var(--dim);overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.v5l .q .rm{flex:none;width:44px;height:52px;display:grid;place-items:center;margin-right:-12px;color:var(--dim)}
.v5l .q .rm v-i{width:17px;height:17px}
/* Stato del computer: andamento degli ultimi due minuti */
.v5 .graph{display:block;width:100%;height:72px;margin-top:10px;overflow:visible}
.v5 .meter{padding:10px 0 12px}
.v5 .meter .top{display:flex;align-items:baseline;gap:14px}
.v5 .meter .top b{flex:1;font-weight:500}
.v5 .meter .top output{font-size:19px;font-weight:650;font-variant-numeric:tabular-nums}
.v5 .meter small{display:block;margin-top:2px;font-size:13px;color:var(--dim)}
/* Da riprendere: quanto manca */
html body .mini-card .v5seen{display:block;height:3px;margin:7px 9px 0;border-radius:2px;background:color-mix(in srgb,var(--text) 18%,transparent);overflow:hidden}
html body .mini-card .v5seen i{display:block;height:100%;background:var(--text)}
/* Foglio */
#v5shade{position:fixed;inset:0;z-index:90;background:rgba(0,0,0,.56);opacity:0;pointer-events:none;transition:opacity .22s}
#v5shade.open{opacity:1;pointer-events:auto}
#v5sheet{position:fixed;z-index:91;left:0;right:0;bottom:0;margin:0 auto;width:100%;max-width:560px;max-height:min(88dvh,820px);display:flex;flex-direction:column;border-radius:22px 22px 0 0;background:color-mix(in srgb,var(--text) 6%,var(--bg));transform:translateY(102%);visibility:hidden;transition:transform .26s cubic-bezier(.2,.8,.2,1),visibility 0s .26s;overscroll-behavior:contain}
#v5sheet.open{transform:none;visibility:visible;transition:transform .26s cubic-bezier(.2,.8,.2,1)}
#v5sheet.drag{transition:none}
#v5sheet .grab{flex:none;touch-action:none;padding:8px 20px 6px}
#v5sheet .grab:before{content:"";display:block;width:36px;height:4px;margin:0 auto 8px;border-radius:2px;background:var(--soft2)}
#v5sheet .hd{display:flex;align-items:center;min-height:44px}
#v5sheet .hd h2{flex:1;min-width:0;font-size:21px;font-weight:650;letter-spacing:-.015em;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
#v5sheet .hd button{flex:none;width:44px;height:44px;display:grid;place-items:center}
#v5sheet .hd .x{margin-right:-11px;color:var(--dim)}
#v5sheet .hd .bk{margin-left:-13px}
#v5sheet .body{flex:1;min-height:0;overflow-y:auto;overscroll-behavior:contain;padding:4px 20px calc(24px + env(safe-area-inset-bottom));scrollbar-width:none}
#v5sheet .body::-webkit-scrollbar{display:none}
/* Sincronia */
.v5 .sync{display:grid;grid-template-columns:1fr 1fr minmax(104px,1.7fr) 1fr 1fr;align-items:center;gap:6px;margin-top:4px}
.v5 .sync button{height:48px;border-radius:14px;background:var(--soft);text-align:center;font-size:14px;font-weight:600}
.v5 .sync button:active{background:var(--soft2)}
.v5 .sync output{text-align:center;font-size:21px;font-weight:650;font-variant-numeric:tabular-nums;white-space:nowrap}
.v5 .sync output small{font-size:13px;font-weight:500;color:var(--dim)}
.v5 .bar{height:4px;margin-top:10px;border-radius:2px;background:var(--soft2);overflow:hidden}
.v5 .bar i{display:block;height:100%;background:var(--text);border-radius:2px;transition:width .5s}
.v5 .bar i.hot{background:#ff6b57}
/* Impostazioni */
#settingsPage.v5set{background:var(--bg)}
#settingsPage .studioEq{display:block;width:100%;margin:12px auto 20px;color:var(--text);max-height:204px}
#settingsPage .studioEq text{fill:currentColor;opacity:.7;font-size:10px}
#settingsPage .v5 .sec{font-size:19px;letter-spacing:-.02em;color:var(--text);margin:28px 0 9px}
#settingsPage .v5 .row{min-height:56px}
#settingsPage .v5 .search input{border-radius:24px;background:var(--soft)}
#settingsPage .v5 .slide{padding:10px 0}
#settingsPage .v5{max-width:640px;margin:0 auto;padding:calc(8px + env(safe-area-inset-top)) 0 18px}
/* Un solo margine in fondo, quello della barra: prima se ne sommavano tre e le pagine scorrevano nel vuoto */
html body #settingsPage#settingsPage.v5set,html body .page:not(#remotePage){padding-bottom:0!important}
html body #queueList,html body #libraryList{padding-bottom:8px}
#settingsPage .v5 h1{font-size:32px;font-weight:700;letter-spacing:-.025em;line-height:1.12}
#settingsPage .v5 .res>.sec:first-child{margin-top:20px}
/* Le righe sfumano prima della barra in basso invece di passarci sotto */
#settingsPage .v5:after{content:"";position:fixed;z-index:5;left:0;right:0;bottom:0;height:calc(112px + env(safe-area-inset-bottom));background:linear-gradient(transparent,var(--bg) 62%);pointer-events:none}
#settingsPage .v5 .up{display:inline-flex;align-items:center;gap:3px;min-height:44px;margin-left:-6px;color:var(--dim);font-size:16px}
#settingsPage .v5 .search{position:relative;margin:16px 0 8px}
#settingsPage .v5 .search v-i{position:absolute;left:14px;top:14px;color:var(--dim)}
#settingsPage .v5 .search input{padding-left:46px}
#settingsPage .v5 .tabs5{display:flex;gap:22px;margin:12px -20px 6px;padding:0 20px;overflow-x:auto;scrollbar-width:none}
#settingsPage .v5 .tabs5::-webkit-scrollbar{display:none}
#settingsPage .v5 .tabs5 button{flex:none;min-height:44px;font-size:15px;font-weight:600;color:var(--dim);white-space:nowrap}
#settingsPage .v5 .tabs5 button.on{color:var(--text)}
#settingsPage .v5 .lead{margin:6px 0 0;font-size:14px;line-height:1.4;color:var(--dim)}
#settingsPage .v5 .pg{animation:v5in .2s ease}
@keyframes v5in{from{opacity:0;transform:translateX(14px)}}
#v5toast{position:fixed;z-index:95;left:50%;bottom:calc(96px + env(safe-area-inset-bottom));max-width:86vw;padding:11px 18px;border-radius:20px;background:var(--text);color:var(--bg);font-size:14px;font-weight:600;transform:translate(-50%,12px);opacity:0;pointer-events:none;transition:.2s}
#v5toast.show{opacity:1;transform:translate(-50%,0)}
@media(prefers-reduced-motion:reduce){#v5sheet,#v5shade,#v5toast,.v5 *{transition:none!important;animation:none!important}}
/* Scheda album/serie chiusa: spostata della sua larghezza (440), sugli schermi larghi restava in vista e copriva la pagina */
html body .media-sheet:not(.open){visibility:hidden;transition:transform .25s ease,visibility 0s .25s}
/* Azioni della libreria: stesso foglio */
html body #v3act{background:rgba(0,0,0,.56);z-index:90}
html body #v3act .box{width:min(560px,100%);border-radius:22px 22px 0 0;background:color-mix(in srgb,var(--text) 6%,var(--bg));padding:22px 20px calc(18px + env(safe-area-inset-bottom))}
html body #v3act h4{font-size:21px;font-weight:650;letter-spacing:-.015em;color:var(--text);margin:0 0 8px}
html body .v3acts i.v3ico{width:17px;height:17px}
html body #v3act .box button{min-height:56px;padding:0!important;font-size:16px!important;font-weight:500}
</style>
<script id="v5script">
(function(){try{
 const page=document.getElementById('settingsPage');if(!page)return;
 const T0=(it,en)=>(typeof uiLang!=='undefined'&&uiLang==='en')?en:it;
 const MAC=document.body.dataset.platform==='mac';
 const T=(it,en)=>{const t=T0(it,en);return MAC?t.replace(/\bPC\b/g,'Mac'):t};
 const E=t=>String(t??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
 const ART=p=>'/api/art?path='+encodeURIComponent(p);
 // Nomi dei file del player; quelli non in elenco si usano cosi' come sono (le voci del menu li mandano gia' giusti).
 const P={next:'chevron-right',prev:'chevron-left',x:'close',ok:'check',start:'library',look:'palette',upd:'download',dl:'download',sub:'subtitles',dev:'amplifier',film:'renderer',pc:'computer',phone:'remote',up:'chevron-down',down:'chevron-down',go:'time',pic:'image'};
 const I=k=>'<v-i'+(k==='up'?' class="flip"':'')+' style="--g:var(--i-'+(P[k]||k)+',var(--i-list))" aria-hidden="true"></v-i>';
 // Coda vuota: cosa ci finisce e dove sceglierlo, invece di una riga grigia in una pagina nera.
 let qKey='';
 if(typeof renderQueue==='function')renderQueue=function(items){items=items||[];
  const el=document.getElementById('queueList'),key=JSON.stringify([document.documentElement.lang,items]);if(qKey===key&&el.firstElementChild)return;qKey=key;
  if(!items.length){
   el.innerHTML='<div class="v5 v5q">'+I('queue')+'<b>'+T('Niente in coda','Nothing in the queue')+'</b><p>'+T('I film e i brani che aggiungi dalla libreria partono uno dopo l’altro.','Movies and songs you add from the library play one after another.')+'</p><button class="btn sm">'+T('Apri la libreria','Open the library')+'</button></div>';
   el.querySelector('button').onclick=()=>window.showPage('libraryPage');return}
  const k=kit(),at=items.findIndex(x=>x.current),now=items[at],next=items.slice(at+1),kind=x=>x.kind==='music'?'music':'movie';
  const art=x=>'<span class="art">'+(x.artPath?'<img src="'+ART(x.artPath)+'" alt="" onerror="this.remove()">':I(kind(x)))+'</span>';
  const send=(c,x)=>{cmd(c,'&kind='+kind(x)+'&index='+x.index+'&path='+encodeURIComponent(x.path||''));setTimeout(()=>pollCompanion(true),350)};
  let h='<div class="v5 v5l">';
  if(now)h+='<div class="now'+(kind(now)==='music'?' sq':'')+'">'+art(now)+'<div class="t"><small>'+T('In riproduzione','Now playing')+'</small><b>'+E(now.title)+'</b>'+(now.subtitle?'<p>'+E(now.subtitle)+'</p>':'')+'</div></div>';
  if(next.length)h+='<div class="top"><b>'+T('A seguire','Up next')+'</b><button '+k.a(()=>send('queue_clear',next[0]))+'>'+T('Svuota','Clear')+'</button></div>'
   +next.map(x=>'<div class="q" data-k="'+kind(x)+'"><button class="go" '+k.a(()=>send('queue_play',x))+'>'+art(x)+'<span class="t"><b>'+E(x.title)+'</b>'+(x.subtitle?'<small>'+E(x.subtitle)+'</small>':'')+'</span></button><button class="rm" aria-label="'+T('Togli dalla coda','Remove from the queue')+': '+E(x.title)+'" '+k.a(()=>send('queue_remove',x))+'>'+I('x')+'</button></div>').join('');
  else h+='<p class="note">'+T('Dopo questo non c’è altro. Aggiungi film e brani dalla libreria.','Nothing after this. Add movies and songs from the library.')+'</p>';
  el.innerHTML=h+'</div>';bind(el,k)};
 // Da riprendere: la barra di quanto si e' visto sotto la locandina.
 if(typeof renderLibrary==='function'){const base=renderLibrary;renderLibrary=function(groups){base(groups);
  document.querySelectorAll('#libraryList [data-item]').forEach(c=>{const x=((window.visibleLibrarySections||[])[+c.dataset.group]?.items||[])[+c.dataset.item];if(!x||!(x.progress>0))return;const b=document.createElement('span');b.className='v5seen';b.innerHTML='<i style="width:'+Math.min(100,x.progress*100)+'%"></i>';c.querySelector('.mini-copy')?.before(b)})}}
 const st=()=>window.remoteState||{},cd=()=>window.companionData||{};
 // ---------- pezzi comuni: ogni vista restituisce HTML, le azioni si legano per numero ----------
 function kit(){const acts=[];const a=f=>'data-a="'+(acts.push(f)-1)+'"';
  return {acts,a,
   sec:t=>t?'<div class="sec">'+E(t)+'</div>':'',
   text:(l,n)=>'<div class="t"><b>'+E(l)+'</b>'+(n?'<small>'+E(n)+'</small>':'')+'</div>',
   row(l,o){o=o||{};return '<button class="row" '+a(o.act)+(o.off?' disabled':'')+'>'+(o.icon?I(o.icon):'')+this.text(l,o.note)+(o.value!=null||o.go!==false?'<span class="val">'+(o.value?'<span>'+E(o.value)+'</span>':'')+(o.go===false?'':I('next'))+'</span>':'')+'</button>'},
   pick(l,on,f,n,off){return '<button class="row pick'+(on?' on':'')+'" aria-pressed="'+!!on+'" '+a(f)+(off?' disabled':'')+'>'+this.text(l,n)+I('ok')+'</button>'},
   toggle(l,n,on,f,off,icon){return '<button class="row" role="switch" aria-checked="'+!!on+'" '+a(f)+(off?' disabled':'')+'>'+(icon?I(icon):'')+this.text(l,n)+'<span class="sw"><i></i></span></button>'},
   btn:(l,f,c,off)=>'<button class="btn '+(c||'')+'" '+a(f)+(off?' disabled':'')+'>'+E(l)+'</button>'}}
 function bind(root,k){root.onclick=e=>{const b=e.target.closest('[data-a]');if(!b||b.disabled||!root.contains(b))return;const f=k.acts[+b.dataset.a];if(f)f(b)}}
 let toastTimer=0;const toastEl=document.createElement('div');toastEl.id='v5toast';toastEl.setAttribute('role','status');document.body.appendChild(toastEl);
 function toast(t){toastEl.textContent=t;toastEl.classList.add('show');clearTimeout(toastTimer);toastTimer=setTimeout(()=>toastEl.classList.remove('show'),2200)}
 // ---------- foglio ----------
 const shade=document.createElement('div');shade.id='v5shade';
 const box=document.createElement('section');box.id='v5sheet';box.className='v5';box.setAttribute('role','dialog');box.setAttribute('aria-modal','true');
 box.innerHTML='<div class="grab"><div class="hd"></div></div><div class="body"></div>';document.body.append(shade,box);
 const hd=box.querySelector('.hd'),body=box.querySelector('.body'),grab=box.querySelector('.grab');
 const Sheet={stack:[],last:'',
  open(v){this.stack=[v];this.last='';body.scrollTop=0;this.draw();box.classList.add('open');shade.classList.add('open');loadMenu();try{pollCompanion(true)}catch(_){}
   if(!(history.state&&history.state.sheet))try{history.pushState({sheet:1,v5:history.state&&history.state.v5},'')}catch(_){}},
  push(v){this.stack.push(v);this.last='';this.draw();body.scrollTop=0;const on=body.querySelector('.pick.on');if(on)on.scrollIntoView({block:'center'})},
  back(){if(this.stack.length<2)return this.close();this.stack.pop();this.last='';this.draw();body.scrollTop=0},
  // Il passo aggiunto alla cronologia si toglie anche chiudendo col dito, se no il gesto indietro andrebbe a vuoto.
  close(back){if(!this.stack.length)return;this.stack=[];if(!back&&history.state&&history.state.sheet)history.back();if(box.contains(document.activeElement))document.activeElement.blur();box.classList.remove('open','drag');box.style.transform='';shade.classList.remove('open')},
  draw(){const v=this.stack[this.stack.length-1];if(!v)return;const k=kit(),r=v(k);
   const sig=r.title+'|'+this.stack.length+'|'+r.html;if(sig===this.last)return;this.last=sig;
   hd.innerHTML=(this.stack.length>1?'<button class="bk" aria-label="'+T('Indietro','Back')+'">'+I('prev')+'</button>':'')+'<h2>'+E(r.title)+'</h2><button class="x" aria-label="'+T('Chiudi','Close')+'">'+I('x')+'</button>';
   const y=body.scrollTop;body.innerHTML=r.html;body.scrollTop=y;bind(body,k);box.setAttribute('aria-label',r.title);if(r.ready)r.ready(body)}};
 hd.addEventListener('click',e=>{const b=e.target.closest('button');if(b)b.classList.contains('bk')?Sheet.back():Sheet.close()});
 shade.onclick=()=>Sheet.close();
 document.addEventListener('keydown',e=>{if(e.key==='Escape')Sheet.close()});
 let dy=0,sy=null;
 grab.addEventListener('pointerdown',e=>{if(e.target.closest('button'))return;sy=e.clientY;dy=0;box.classList.add('drag');grab.setPointerCapture(e.pointerId)});
 grab.addEventListener('pointermove',e=>{if(sy===null)return;dy=Math.max(0,e.clientY-sy);box.style.transform='translateY('+dy+'px)'});
 const drop=()=>{if(sy===null)return;sy=null;box.classList.remove('drag');box.style.transform='';if(dy>90)Sheet.close()};
 grab.addEventListener('pointerup',drop);grab.addEventListener('pointercancel',drop);
 // Dati vivi: si ridisegna solo se cambia qualcosa e nessuno sta scrivendo o trascinando.
 // Tastiera del telefono aperta: il foglio sale sopra, se no il campo restava coperto.
 const vv=window.visualViewport,lift=()=>{const k=Sheet.stack.length?Math.max(0,window.innerHeight-vv.height-vv.offsetTop):0;box.style.bottom=k>60?k+'px':'';box.style.maxHeight=k>60?(vv.height-12)+'px':''};
 if(vv){vv.addEventListener('resize',lift);vv.addEventListener('scroll',lift)}
 let held=false;body.addEventListener('pointerdown',()=>held=true);['pointerup','pointercancel'].forEach(n=>window.addEventListener(n,()=>setTimeout(()=>held=false,50)));
 setInterval(()=>{if(!Sheet.stack.length||held||document.hidden)return;if(document.activeElement&&document.activeElement.tagName==='INPUT'&&box.contains(document.activeElement))return;Sheet.draw()},500);
 setInterval(()=>{if(Sheet.stack.length&&!document.hidden)try{pollCompanion(true)}catch(_){}},1600);
 const soon=()=>[200,700].forEach(ms=>setTimeout(()=>{try{pollCompanion(true)}catch(_){}},ms));
 const choose=(title,items,note)=>k=>({title,html:(note?'<p class="note">'+E(note)+'</p>':'')+(items().map(x=>k.pick(x.label,x.on,()=>{x.act();Sheet.back()},x.note)).join('')||'<div class="empty">'+T('Nessuna scelta disponibile.','No choices available.')+'</div>')});
 const pickAt=(k,l,items,o)=>{const on=items().find(x=>x.on);return k.row(l,Object.assign({value:on?on.label:'',act:()=>Sheet.push(choose(l,items))},o||{}))};
 // ---------- sottotitoli ----------
 const track=(c,id)=>{cmd(c,'&id='+encodeURIComponent(id));soon()};
 const mark=(list,x)=>{list.forEach(t=>t.selected=t===x)};
 const viewSubs=k=>{const d=cd(),s=st(),list=d.subtitleTracks||[];
  if(!s.HasPlayback)return {title:T('Sottotitoli','Subtitles'),html:'<div class="empty">'+T('Avvia un film per scegliere i sottotitoli.','Start a film to choose subtitles.')+'</div>'};
  return {title:T('Sottotitoli','Subtitles'),html:k.pick(T('Disattivati','Off'),d.subtitlesOff,()=>{mark(list,null);d.subtitlesOff=true;track('subtitle_track',-1);Sheet.draw()})
   +list.map(t=>k.pick(t.label||T('Traccia','Track'),t.selected&&!d.subtitlesOff,()=>{mark(list,t);d.subtitlesOff=false;track('subtitle_track',t.id);Sheet.draw()})).join('')
   +k.sec(T('Altri sottotitoli','More subtitles'))
   +k.row(T('Scarica sottotitoli','Download subtitles'),{icon:'dl',note:T('La ricerca si apre sul player','The search opens on the player'),go:false,off:!s.SubtitleDownloadAvailable,act:()=>{cmd('subtitle_download');Sheet.close()}})
   +k.row(T('Riallinea all’audio','Realign to the audio'),{icon:'sync',note:T('Per un file di sottotitoli esterno','For an external subtitle file'),go:false,off:!s.SubtitleRealignAvailable,act:()=>{cmd('subtitle_realign');Sheet.close()}})}};
 // ---------- audio e sincronia ----------
 const devices=()=>[''].concat(st().AudioDevices||[]).map(v=>({label:v||T('Predefinito','Default'),on:(st().AudioDevice||'')===v,act:()=>{st().AudioDevice=v;cmd('audio_device','&value='+encodeURIComponent(v))}}));
 const viewAudio=k=>{const d=cd(),s=st(),list=d.audioTracks||[],run=!!s.AudioAutoSyncRunning,dis=!s.AudioDelayAvailable,v=s.AudioDelayMs||0;
  const b=n=>'<button '+k.a(()=>cmd('avdelay','&step='+n))+(dis?' disabled':'')+' aria-label="'+(n>0?'+':'−')+Math.abs(n)+' ms">'+(n>0?'+':'−')+Math.abs(n)+'</button>';
  return {title:T('Audio','Audio'),html:(s.HasPlayback?k.sec(T('Traccia','Track'))+(list.map(t=>k.pick(t.label||T('Traccia','Track'),t.selected,()=>{mark(list,t);track('audio_track',t.id);Sheet.draw()})).join('')||'<div class="empty">'+T('Nessuna traccia audio.','No audio tracks.')+'</div>')
   +k.sec(T('Sincronia con il video','Sync with the video'))
   +'<div class="sync">'+b(-50)+b(-10)+'<output>'+(s.AudioDelayCurve?T('Variabile','Variable'):(v>0?'+':v<0?'−':'')+Math.abs(v)+' <small>ms</small>')+'</output>'+b(10)+b(50)+'</div>'
   +(run?'<div class="bar"><i style="width:'+Math.round((s.AudioAutoSyncProgress||0)*100)+'%"></i></div>':'')
   +'<div class="btns">'+k.btn(run?T('Ferma','Stop'):T('Allinea da solo','Align automatically'),()=>cmd('avdelay',run?'&stop=1':'&auto=1'),'',!run&&!s.AudioAutoSyncAvailable)+k.btn(T('Azzera','Reset'),()=>cmd('avdelay','&reset=1'),'',dis||run||(!v&&!s.AudioDelayCurve))+'</div>'
   +'<p class="note">'+E(!run&&s.AudioAutoSyncNote?s.AudioAutoSyncNote:T('Più ritarda l’audio, meno lo anticipa. Resta salvato per questo film.','Plus delays the audio, minus advances it. Saved for this film.'))+'</p>':'')
   +k.sec(T('Uscita','Output'))+pickAt(k,T('Dispositivo','Device'),devices)}};
 // ---------- opzioni: il menu del player, voce per voce ----------
 let menu=[],menuBusy=false;
 async function loadMenu(){if(menuBusy)return;menuBusy=true;try{const r=await api('/api/menu');if(r.ok){menu=(await r.json()).items||[];if(Sheet.stack.length&&!held)Sheet.draw()}}catch(_){}finally{menuBusy=false}}
 setInterval(()=>{if(Sheet.stack.some(v=>v.menu)&&!document.hidden)loadMenu()},1600);
 const node=key=>{let list=menu,hit=null;while(list){const n=list.find(x=>key===x.k||key.startsWith(x.k+'/'));if(!n)return null;if(n.k===key)return n;list=n.n}return hit};
 const runMenu=n=>{cmd('menu','&key='+encodeURIComponent(n.k));if(n.pc){Sheet.close();toast(T('Aperto sul player','Opened on the player'))}else [150,600,1500].forEach(ms=>setTimeout(loadMenu,ms))};
 // Una riga del menu: sottomenu con il valore scelto, scelta con la spunta, oppure azione.
 const menuRow=(k,n,icon)=>{
  if(n.k.endsWith('/Capitoli')){const now=chaps().find(x=>x.on);return k.row(n.t,{icon:'chapters',off:n.off,value:now?now.label.replace(/^\s*[\d:]+\s+/,''):'',act:()=>Sheet.push(choose(n.t,chaps))})}
  if(n.n){const on=n.n.filter(x=>x.on),one=on.length===1&&n.n.length>1&&!n.n.some(x=>x.n||x.pc)?on[0].t:'';return k.row(n.t,{icon:n.i,off:n.off,value:n.v||one,act:()=>Sheet.push(viewMenu(n.k))})}
  if(icon===false)return k.pick(n.t,n.on,()=>runMenu(n),n.v,n.off);
  return '<button class="row" '+k.a(()=>runMenu(n))+(n.off?' disabled':'')+(n.on?' aria-pressed="true"':'')+'>'+I(n.i)+k.text(n.t,n.v)+(n.on?'<span class="val">'+I('ok')+'</span>':n.pc?'<span class="val">'+I('computer')+'</span>':'')+'</button>'};
 // Livello di sole scelte (tracce, formati, preset): elenco pulito con la spunta; altrimenti righe con l'icona.
 const viewMenu=key=>Object.assign(k=>{const n=node(key);if(!n||!n.n)return {title:n?n.t:'',html:'<div class="empty">'+T('Voce non disponibile adesso.','Not available right now.')+'</div>'};
  const plain=n.n.every(x=>!x.n&&!x.pc)&&n.n.some(x=>x.on);
  return {title:n.t,html:n.n.map(x=>(x.sep?'<div class="gap"></div>':'')+menuRow(k,x,plain?false:undefined)).join('')||'<div class="empty">'+T('Nessuna scelta disponibile.','No choices available.')+'</div>'}},{menu:true});
 const chaps=()=>(cd().chapters||[]).map(c=>({label:c.label,on:c.selected,act:()=>{track('chapter',c.id)}}));
 const viewOptions=Object.assign(k=>{const s=st(),d=cd(),p=s.HasPlayback,scr=d.screens||[],kids=key=>((node(key)||{}).n||[]),rows=l=>l.map(n=>(menuRow(k,n))).join('');
  const top=key=>{const n=node(key);return n?menuRow(k,n):''},chosen=scr.find(x=>x.current);
  const h=k.sec(T('Riproduzione','Playback'))+k.row(T('Vai al minuto','Go to time'),{icon:'go',value:p&&s.Duration>0?fmt(s.Position):'',off:!p||!(s.Duration>0),act:()=>Sheet.push(viewTime)})+rows(kids('/Riproduzione'))
   +k.sec(T('Immagine e suono','Picture and sound'))+top('/Video')+top('/Audio')+top('/Sottotitoli')
   +k.sec(T('Sullo schermo','On the screen'))
   +k.row('Cast',{icon:'person',go:false,off:!s.CastAvailable,act:()=>{cmd('cast');Sheet.close()}})
   +k.toggle('Spotlight','',s.Spotlight,()=>{s.Spotlight=!s.Spotlight;cmd('spotlight');Sheet.draw()},false,'spotlight')
   +(s.ExtendedFullscreenAvailable?k.row(T('Schermo intero esteso','Extended full screen'),{icon:'maximize',note:T('Il film su tutti gli schermi insieme','The film across all screens'),go:false,act:()=>cmd('fullscreen_extended')}):'')
   +(scr.length>1?k.row(T('Sposta il player','Move the player'),{icon:'computer',value:chosen?chosen.label:'',act:()=>Sheet.push(choose(T('Sposta il player','Move the player'),()=>(cd().screens||[]).map(x=>({label:x.label,on:x.current,act:()=>{cmd('screen','&key='+encodeURIComponent(x.key));soon()}}))))}):'')
   +k.sec(T('Altro','More'))+top('/Dispositivi')+top('/Strumenti');
  return {title:T('Opzioni','Options'),html:menu.length?h:'<div class="empty">'+T('Carico il menu…','Loading the menu…')+'</div>'}},{menu:true});
 // ---------- vai al minuto ----------
 const viewTime=k=>{const len=st().Duration||0,long=len>=3600;
  const parse=t=>{const a=String(t).trim().replace(/[^0-9]+/g,':').split(':').filter(x=>x!=='').map(Number);if(!a.length)return NaN;return a.length===1?a[0]*60:a.length===2?(long?a[0]*3600+a[1]*60:a[0]*60+a[1]):a[0]*3600+a[1]*60+a[2]};
  const go=()=>{const v=parse(body.querySelector('input').value);if(!isFinite(v))return body.querySelector('input').focus();cmd('seek','&pos='+encodeURIComponent(Math.max(0,Math.min(Math.max(0,len-2),v))));Sheet.close()};
  return {title:T('Vai al minuto','Go to time'),html:'<input class="field" inputmode="decimal" enterkeyhint="go" autocomplete="off" aria-label="'+T('Punto del film','Point in the film')+'" placeholder="'+(long?'1:35':'3:20')+'"><p class="note">'+(long?T('Minuti (95), ore e minuti (1:35) oppure ore, minuti e secondi (1:35:20).','Minutes (95), hours and minutes (1:35) or hours, minutes and seconds (1:35:20).'):T('Minuti (3) oppure minuti e secondi (3:20).','Minutes (3) or minutes and seconds (3:20).'))+'</p><div class="btns">'+k.btn(T('Vai','Go'),go,'main')+'</div>',
   ready:b=>{const i=b.querySelector('input');setTimeout(()=>i.focus(),260);i.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();go()}}}}};
 // ---------- tastiera ----------
 let typed='',typeTimer=0;const sendText=()=>{clearTimeout(typeTimer);cmd('text','&value='+encodeURIComponent(typed))};
 const viewKeys=k=>({title:T('Scrivi sul player','Type on the player'),html:'<input class="field" type="text" autocomplete="off" autocapitalize="sentences" enterkeyhint="search" aria-label="'+T('Testo','Text')+'" placeholder="'+T('Titolo, ricerca o testo','Title, search or text')+'"><p class="note">'+T('Il testo compare sul player mentre scrivi.','The text appears on the player as you type.')+'</p><div class="btns">'
   +k.btn(T('Cancella','Clear'),()=>{typed='';const i=body.querySelector('input');i.value='';sendText();i.focus()})+k.btn(T('Invio','Enter'),()=>{sendText();cmd('keyenter')},'main')+'</div>',
  ready:b=>{const i=b.querySelector('input');i.value=typed;setTimeout(()=>i.focus(),260);i.oninput=()=>{typed=i.value;clearTimeout(typeTimer);typeTimer=setTimeout(sendText,120)};i.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();sendText();cmd('keyenter')}}}});
 // ---------- la pagina dei comandi apre questi fogli ----------
 window.openTrackSheet=t=>Sheet.open(t==='audio'?viewAudio:t==='chapter'?choose(T('Capitoli','Chapters'),chaps):viewSubs);
 window.optOpen=p=>Sheet.open(p==='sync'?viewAudio:viewOptions);
 const on=(id,f)=>{const b=document.getElementById(id);if(b){b.removeAttribute('onclick');b.onclick=e=>{e.stopPropagation();f()}}};
 on('keyboardToggle',()=>{typed='';Sheet.open(viewKeys)});on('moreToggle',()=>Sheet.open(viewOptions));on('infoToggle',()=>{if(!st().HasPlayback)return toast(T('Avvia un film per vedere le informazioni','Start a film to see its information'));cmd('info')});
 document.addEventListener('click',e=>{if(e.target.id==='currentTime'&&(st().Duration||0)>0){e.stopPropagation();e.preventDefault();Sheet.open(viewTime)}},true);

 // ================= Impostazioni =================
 const page=document.getElementById('settingsPage');if(!page)return;
 const root=document.createElement('div');root.className='v5';page.appendChild(root);page.classList.add('v5set');page.dataset.cat='index';
 let data=null,failed=false,route='',tab={},query='',pc=null,seq=0;
 // Le sezioni di "Generali" del player divise per argomento; quelle nuove finiscono da sole in "Altro".
 const GEN=[['g-play','play',()=>T('Riproduzione','Playback'),()=>T('Lingue, motore video, dischi, dimensionamento','Languages, video engine, discs, sizing'),['Riproduzione','Immagine a schermo intero']],
  ['g-start','start',()=>T('Avvio e libreria','Startup and library'),()=>T('Schermo, Spotlight, fonte predefinita','Screen, Spotlight, default source'),['Avvio','Spotlight','Libreria']],
  ['g-look','look',()=>T('Aspetto e lingua','Look and language'),()=>T('Tema, colori, lingua','Theme, colours, language'),['Aspetto','Interfaccia']],
  ['g-upd','upd',()=>T('Aggiornamenti e dati','Updates and data'),()=>T('Versioni e fonti dei metadati','Versions and metadata sources'),['Aggiornamenti','Metadati']]];
 const prov=id=>(data&&data.providers||[]).find(p=>p.id===id);
 const known=GEN.flatMap(g=>g[4]);
 function pages(){
  const out=[],gen=prov('Generali'),add=(grp,id,icon,label,note,p,sections)=>out.push({grp,id,icon,label,note,p,sections});
  if(gen){GEN.forEach(g=>{const s=gen.sections.filter(x=>g[4].includes(x.id||x.title));if(s.length)add('p',g[0],g[1],g[2](),g[3](),gen,s)});
   const rest=gen.sections.filter(x=>!known.includes(x.id||x.title));if(rest.length)add('p','g-more','more',T('Altro','More'),'',gen,rest)}
  const one=(id,icon,label,note)=>{const p=prov(id);if(p)add('p',id,icon,label,note,p,p.sections)};
  one('Cinecore Audio','audio','Cinecore Audio',T('Equalizzatore, volume, passaggi fra i brani','Equaliser, volume, transitions between tracks'));
  one('Sottotitoli','sub',T('Sottotitoli','Subtitles'),T('Caricamento, testo, posizione','Loading, text, position'));
  one('Dispositivi','dev',T('Dispositivi e servizi','Devices and services'),T('Amplificatore, luci, Trakt, Last.fm','Amplifier, lights, Trakt, Last.fm'));
  (data&&data.providers||[]).filter(p=>!['Generali','Cinecore Audio','Sottotitoli','Dispositivi'].includes(p.id)).forEach(p=>add('e',p.id,/audio/i.test(p.id)?'audio':/sub/i.test(p.id)?'sub':'film',p.title,p.available?'':T('Non disponibile su questo computer','Not available on this computer'),p,p.sections));
  return out;
 }
 async function load(){try{const r=await api('/api/settings');if(r.status===401){location.replace('/');return}if(!r.ok)throw 0;data=await r.json();failed=false}catch(_){failed=!data}}
 let chain=Promise.resolve();
 // Una modifica alla volta e nell'ordine dei tocchi; se il player rifiuta si torna al valore vero.
 function set(p,s,value,redraw){s.value=value;if(redraw!==false)draw();
  chain=chain.then(async()=>{let ok=false,reload=true;
   try{const r=await api('/api/settings/set?provider='+encodeURIComponent(p.id)+'&key='+encodeURIComponent(s.key)+'&value='+encodeURIComponent(value));if(r.status===401){location.replace('/');return}const j=await r.json();ok=r.ok&&j.ok!==false;reload=!ok||j.reload}catch(_){}
   if(!ok)toast(T('Impostazione non cambiata','Setting not changed'));
   if(reload){await load();draw();if(Sheet.stack.length)Sheet.draw()}});}
 const same=(a,b)=>String(a).toLowerCase()===String(b).toLowerCase();
 // Scale di numeri (bande dell'equalizzatore, intensita', millisecondi): un cursore invece di un elenco lungo.
 const numeric=c=>c.length>=7&&c.every(x=>/^[+\-−]?\d+([.,]\d+)?\s*(%|dB|ms|nit|MB|s|px|Hz)?$/i.test(String(x.label).trim()));
 function eqGraph(settings){
  const bands=settings.filter(s=>/\|band:\d+$/.test(s.key)&&s.choices?.length>1);
  if(bands.length<2)return '';
  const points=bands.map((s,i)=>{
   const k=s.choices.findIndex(c=>same(c.value,s.value));
   return [12+276*i/(bands.length-1),106-96*Math.max(k,0)/(s.choices.length-1)];
  });
  const labels=[0,Math.floor(bands.length/2),bands.length-1].map((i,n)=>'<text x="'+points[i][0]+'" y="125" text-anchor="'+['start','middle','end'][n]+'">'+E(bands[i].label)+'</text>').join('');
  return '<svg class="studioEq" viewBox="0 0 300 130" aria-label="EQ" role="img">'+[10,34,58,82,106].map(y=>'<path d="M12 '+y+'h276" stroke="currentColor" opacity=".16"/>').join('')+'<polyline points="'+points.map(p=>p.join(',')).join(' ')+'" fill="none" stroke="currentColor" stroke-width="1.8"/>'+points.map(p=>'<circle cx="'+p[0]+'" cy="'+p[1]+'" r="3" fill="currentColor"/>').join('')+labels+'</svg>';
 }
 function syncEq(r){
  const graph=root.querySelector('.studioEq');
  if(!graph||!r.dataset.k?.includes('|band:'))return;
  const sliders=[...root.querySelectorAll('input[type=range]')].filter(s=>s.dataset.k?.includes('|band:'));
  const dots=graph.querySelectorAll('circle');
  if(sliders.length!==dots.length)return;
  sliders.forEach((s,i)=>dots[i].setAttribute('cy',106-96*s.value/s.max));
  graph.querySelector('polyline').setAttribute('points',[...dots].map(d=>d.getAttribute('cx')+','+d.getAttribute('cy')).join(' '));
 }
 function setting(k,p,s,where){const l=s.label||'',n=(where?where+(s.description?'. ':''):'')+(s.description||''),c=s.choices||[];
  switch(s.kind){
   case 'toggle':return k.toggle(l,n,s.value==='1',()=>set(p,s,s.value==='1'?'0':'1'));
   case 'choice':{const i=c.findIndex(x=>same(x.value,s.value));
    if((numeric(c)||s.key?.includes('|band:'))&&i>=0&&c.length>1){const id=k.acts.push(null)-1;return '<div class="slide"><div class="top"><b>'+E(l)+'</b><output>'+E(c[i].label)+'</output></div>'+(n?'<small>'+E(n)+'</small>':'')+'<input type="range" min="0" max="'+(c.length-1)+'" step="1" value="'+i+'" style="--p:'+(i/(c.length-1)*100)+'%" aria-label="'+E(l)+'" aria-valuetext="'+E(c[i].label)+'" data-p="'+E(p.id)+'" data-k="'+E(s.key)+'"></div>'}
    return k.row(l,{note:n,value:i>=0?c[i].label:(s.action||T('Scegli','Choose')),act:()=>Sheet.open(kk=>({title:l,html:c.map(x=>kk.pick(x.label,same(x.value,s.value),()=>{Sheet.close();set(p,s,x.value)})).join('')}))})}
   case 'step':return '<div class="row">'+k.text(l,n)+'<span class="step"><button '+k.a(()=>set(p,s,'-1'))+' aria-label="'+T('Precedente','Previous')+'">'+I('prev')+'</button><span>'+E(s.action||'')+'</span><button '+k.a(()=>set(p,s,'1'))+' aria-label="'+T('Successivo','Next')+'">'+I('next')+'</button></span></div>';
   case 'action':return '<div class="row">'+k.text(l,n)+k.btn(s.action||T('Apri','Open'),()=>{set(p,s,'do',false);toast(T('Inviato al player','Sent to the player'))},'sm')+'</div>';
   case 'colors':return '<div class="row">'+k.text(l,n)+'</div><div class="dots">'+c.map(x=>'<button class="'+(same(x.value,s.value)?'on':'')+'" style="background:'+E(x.label)+'" aria-label="'+E(x.label)+'" '+k.a(()=>set(p,s,x.value))+'></button>').join('')+'</div>';
   default:return '<div class="row">'+k.text(l,n)+'<span class="val"><span>'+E(s.action||s.value||'')+'</span></span></div>';
  }}
 const head=(t,up)=>(up?'<button class="up" data-up="1">'+I('prev')+T('Impostazioni','Settings')+'</button>':'')+'<h1>'+E(t)+'</h1>';
 function results(k){const q=query.trim().toLowerCase();if(!q)return '';let n=0,h='';
  pages().forEach(g=>{if(!g.p.available)return;const seen=new Set();(g.sections||[]).forEach(x=>x.settings.forEach(s=>{if(n>=40||seen.has(s.key)||!((s.label||'')+' '+(s.description||'')+' '+x.title).toLowerCase().includes(q))return;seen.add(s.key);n++;
   h+=setting(k,g.p,s,g.label+(x.title&&x.title!==g.label?', '+x.title:''))}))});
  return h||'<div class="empty">'+T('Nessuna impostazione trovata.','No settings found.')+'</div>'}
 function index(k){const list=pages(),go=x=>k.row(x.label,{icon:x.icon,note:x.note,act:()=>open(x.id)});
  if(!data)return failed?'<div class="empty">'+T('Il player non risponde.','The player is not responding.')+'<div class="btns" style="justify-content:center">'+k.btn(T('Riprova','Try again'),()=>{failed=false;draw();load().then(draw)})+'</div></div>':'<div class="empty">'+T('Carico le impostazioni…','Loading settings…')+'</div>';
  const eng=list.filter(x=>x.grp==='e');
  return k.sec('Player')+list.filter(x=>x.grp==='p').map(go).join('')+(eng.length?k.sec(T('Motori video e audio','Video and audio engines'))+eng.map(go).join(''):'')
   +k.sec(T('Altro','More'))+go({id:'pc',icon:'pc',label:T('Stato del computer','Computer status'),note:T('Processore, memoria, scheda video, dischi','Processor, memory, graphics card, disks')})+go({id:'remote',icon:'phone',label:T('Questo telecomando','This remote'),note:T('Pagina iniziale, blocchi, vibrazione','Start page, blocks, vibration')})}
 function remotePage(k){const starts=[['remotePage',T('Telecomando','Remote')],['queuePage',T('Coda','Queue')],['libraryPage',T('Libreria','Library')]],s=starts.find(x=>x[0]===prefs.start)||starts[0];
  const apply=f=>()=>{f();draw()},save=()=>{try{localStorage.setItem(layoutKey,JSON.stringify([...hidden]))}catch(_){}applyLayout()};
  return '<p class="lead">'+T('Valgono solo per questo telefono.','For this phone only.')+'</p>'+k.sec(T('Uso','Use'))
   +k.row(T('Pagina iniziale','Start page'),{value:s[1],act:()=>Sheet.open(kk=>({title:T('Pagina iniziale','Start page'),html:starts.map(x=>kk.pick(x[1],x===s,()=>{setPref('start',x[0]);Sheet.close();draw()})).join('')}))})
   +(navigator.vibrate?k.toggle(T('Vibrazione al tocco','Vibrate on touch'),'',prefs.vibrate,apply(()=>setPref('vibrate',!prefs.vibrate))):'')
   +k.sec(T('Blocchi della pagina comandi','Blocks on the controls page'))
   +blockOrder.map((b,i)=>{const n=tr(blockKeys[b]),vis=!hidden.has(b);return '<div class="row"><div class="t"><b>'+E(n)+'</b></div><span class="step"><button '+k.a(apply(()=>moveBlock(b,-1)))+(i?'':' disabled')+' aria-label="'+E(n)+': '+T('sposta su','move up')+'">'+I('up')+'</button><button '+k.a(apply(()=>moveBlock(b,1)))+(i<blockOrder.length-1?'':' disabled')+' aria-label="'+E(n)+': '+T('sposta giù','move down')+'">'+I('down')+'</button></span><button role="switch" aria-checked="'+vis+'" aria-label="'+E(n)+'" '+k.a(apply(()=>{vis?hidden.add(b):hidden.delete(b);save()}))+'><span class="sw" style="display:block"><i></i></span></button></div>'}).join('')
   +'<div class="btns">'+k.btn(T('Ripristina il telecomando','Reset the remote'),apply(()=>{resetLayout();toast(T('Telecomando ripristinato','Remote reset'))}))+'</div>'}
 // Ultimi due minuti di ogni misura: una lettura ogni due secondi, curva morbida a tutta larghezza.
 const hist={},SPAN=120000;
 function remember(p){if(!p||!p.available)return;const now=Date.now(),g=p.gpu,add=(k,v)=>{if(v==null||isNaN(v))return;const a=hist[k]||(hist[k]=[]);a.push([now,+v]);while(a.length&&now-a[0][0]>SPAN)a.shift()};
  add('cpu',p.cpu.load);add('mem',p.memory.used/p.memory.total*100);add('rx',p.network.rxMbps);add('tx',p.network.txMbps);
  if(g){add('gpu',g.load);add('vram',g.memUsed/g.memTotal*100);add('temp',g.temp);add('watt',g.power)}}
 function curve(id,top){const a=hist[id]||[],now=Date.now(),W=320,H=72,span=a.length?Math.max(6000,now-a[0][0]):SPAN;top=top||Math.max(1,...a.map(x=>x[1]))*1.15;
  const p=a.map(x=>[W-(now-x[0])/span*W,H-2-Math.max(0,Math.min(1,x[1]/top))*(H-6)]);if(p.length)p.push([W,p[p.length-1][1]]);
  let d='';p.forEach((q,i)=>{if(!i){d='M'+q.map(n=>n.toFixed(1)).join(' ');return}const o=p[i-1],m=(o[0]+q[0])/2;d+='C'+[m,o[1],m,q[1],q[0],q[1]].map(n=>n.toFixed(1)).join(' ')});
  return '<svg class="graph" viewBox="0 0 '+W+' '+H+'" preserveAspectRatio="none" aria-hidden="true"><defs><linearGradient id="g-'+id+'" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--accent)" stop-opacity=".42"/><stop offset="1" stop-color="var(--accent)" stop-opacity="0"/></linearGradient></defs><path d="M0 '+(H-1)+'H'+W+'" stroke="currentColor" opacity=".14" vector-effect="non-scaling-stroke"/>'
   +(d?'<path d="'+d+'L'+W+' '+H+'L'+p[0][0].toFixed(1)+' '+H+'Z" fill="url(#g-'+id+')"/><path d="'+d+'" fill="none" stroke="var(--accent)" stroke-width="2" stroke-linejoin="round" vector-effect="non-scaling-stroke"/>':'')+'</svg>'}
 function pcPage(k){const p=pc;if(!p)return '<div class="empty">'+T('Leggo i sensori…','Reading the sensors…')+'</div>';if(!p.available)return '<div class="empty">'+T('Monitoraggio non disponibile su questo sistema.','Monitoring not available on this system.')+'</div>';
  const gb=b=>(b/1073741824).toLocaleString(T('it','en'),{maximumFractionDigits:b>=1e11?0:1})+' GB',ok=v=>v!=null&&!isNaN(v),mb=v=>v.toLocaleString(T('it','en'),{minimumFractionDigits:1,maximumFractionDigits:1})+' Mbit/s';
  const m=(l,v,n,pct,hot)=>'<div class="slide"><div class="top"><b>'+E(l)+'</b><output>'+E(v)+'</output></div>'+(n?'<small>'+E(n)+'</small>':'')+(ok(pct)?'<div class="bar"><i class="'+(hot?'hot':'')+'" style="width:'+Math.max(0,Math.min(100,pct))+'%"></i></div>':'')+'</div>';
  const g=p.gpu,b=p.battery;
  const c=(id,l,v,n,top)=>'<div class="meter"><div class="top"><b>'+E(l)+'</b><output>'+E(v)+'</output></div>'+(n?'<small>'+E(n)+'</small>':'')+curve(id,top)+'</div>';
  return '<p class="lead">'+E(p.machine||'')+(p.uptimeMinutes?', '+T('acceso da ','on for ')+(p.uptimeMinutes>=60?Math.floor(p.uptimeMinutes/60)+' h ':'')+p.uptimeMinutes%60+' min':'')+'</p>'
   +k.sec(T('Processore e memoria','Processor and memory'))+c('cpu','CPU',p.cpu.load==null?'…':Math.round(p.cpu.load)+'%',ok(p.cpu.temp)?p.cpu.temp+' °C':'',100)+c('mem',T('Memoria','Memory'),gb(p.memory.used)+' / '+gb(p.memory.total),'',100)
   +(g?k.sec(g.name||'GPU')+c('gpu',T('Utilizzo','Load'),Math.round(g.load)+'%',g.clock?Math.round(g.clock)+' MHz':'',100)+c('vram',T('Memoria video','Video memory'),gb(g.memUsed*1048576)+' / '+gb(g.memTotal*1048576),'',100)+(ok(g.temp)?c('temp',T('Temperatura','Temperature'),Math.round(g.temp)+' °C',g.fan>0?T('Ventola ','Fan ')+Math.round(g.fan)+'%':'',100):'')+(ok(g.power)?c('watt',T('Consumo','Power'),Math.round(g.power)+' W','',g.powerLimit>0?g.powerLimit:0):''):'')
   +(b?k.sec(T('Batteria','Battery'))+m(b.charging?T('In carica','Charging'):T('A batteria','On battery'),b.percent+'%','',b.percent,b.percent<15):'')
   +k.sec(T('Rete','Network'))+c('rx',T('Ricezione','Download'),mb(p.network.rxMbps),'',0)+c('tx',T('Invio','Upload'),mb(p.network.txMbps),'',0)
   // I dischi in rete dichiarano capienze finte (1 PB libero): senza barra non dicono nulla, si saltano.
   +((p.disks||[]).length?k.sec(T('Dischi','Disks'))+p.disks.filter(d=>d.total<1e15).map(d=>m(d.name+(d.label?' '+d.label:''),gb(d.free)+' '+T('liberi','free'),'',(d.total-d.free)/d.total*100,d.free/d.total<.05)).join(''):'')}
 function draw(anim){
  const k=kit();let h;
  if(!route)h=head(T('Impostazioni','Settings'))+'<div class="search">'+I('search')+'<input class="field" type="search" placeholder="'+T('Cerca','Search')+'" aria-label="'+T('Cerca nelle impostazioni','Search settings')+'" value="'+E(query)+'"></div><div class="res">'+(query.trim()?results(k):index(k))+'</div>';
  else if(route==='remote')h=head(T('Questo telecomando','This remote'),1)+remotePage(k);
  else if(route==='pc')h=head(T('Stato del computer','Computer status'),1)+pcPage(k);
  else{const g=pages().find(x=>x.id===route);
   if(!g){if(data){route='';return draw()}h=head('',1)+'<div class="empty">'+T('Carico le impostazioni…','Loading settings…')+'</div>'}
   else{let sec=g.sections||[];const groups=[...new Set(sec.map(s=>s.group).filter(Boolean))];h=head(g.label,1);
    if(!g.p.available)h+='<div class="empty">'+T('Non disponibile su questo computer.','Not available on this computer.')+'</div>';
    else{if(g.p.note)h+='<p class="lead">'+E(g.p.note)+'</p>';
     if(groups.length>1){const c=groups.includes(tab[route])?tab[route]:groups[0];sec=sec.filter(s=>s.group===c);h+='<div class="tabs5">'+groups.map(x=>'<button class="'+(x===c?'on':'')+'" '+k.a(()=>{tab[route]=x;draw()})+'>'+E(x)+'</button>').join('')+'</div>'}
     h+=sec.map(s=>k.sec(s.title)+eqGraph(s.settings)+s.settings.map(x=>setting(k,g.p,x)).join('')).join('')}}}
  const y=window.scrollY,ts=root.querySelector('.tabs5'),tx=ts?ts.scrollLeft:0;
  root.innerHTML='<div class="'+(anim?'pg':'')+'">'+h+'</div>';bind(root,k);if(!anim)window.scrollTo(0,y);const nt=root.querySelector('.tabs5');if(nt)nt.scrollLeft=tx;
  const q=root.querySelector('.search input');if(q)q.oninput=()=>{query=q.value;const kk=kit();root.querySelector('.res').innerHTML=query.trim()?results(kk):index(kk);bind(root,kk)};
 }
 function open(id,back){route=id;if(id==='pc'){pc=null;pollPc()}draw(true);window.scrollTo(0,0);if(id&&!back)try{history.pushState({v5:id},'')}catch(_){}}
 // Anche il gesto "indietro" del telefono torna all'indice (o chiude il foglio).
 window.addEventListener('popstate',()=>{const s=history.state||{};
  if(Sheet.stack.length){if(s.sheet)return;if(Sheet.stack.length>1){Sheet.back();try{history.pushState({sheet:1,v5:s.v5},'')}catch(_){}}else Sheet.close(true);return}
  if(route&&(s.v5||'')!==route)open(s.v5||'',true)});
 root.addEventListener('click',e=>{if(e.target.closest('[data-up]')){if(history.state&&history.state.v5===route)history.back();else open('',true)}});
 const setOf=el=>{const p=prov(el.dataset.p);let f=null;p&&p.sections.forEach(x=>x.settings.forEach(s=>{if(s.key===el.dataset.k)f=s}));return f&&[p,f]};
 root.addEventListener('input',e=>{const r=e.target;if(r.type!=='range')return;const x=setOf(r);if(!x)return;const c=x[1].choices[+r.value];r.style.setProperty('--p',r.value/r.max*100+'%');r.closest('.slide').querySelector('output').textContent=c.label;r.setAttribute('aria-valuetext',c.label);syncEq(r)});
 root.addEventListener('change',e=>{const r=e.target;if(r.type!=='range')return;const x=setOf(r);if(x)set(x[0],x[1],x[1].choices[+r.value].value,false)});
 async function pollPc(){if(route!=='pc'||!page.classList.contains('active')||document.hidden)return;try{const r=await api('/api/pc');if(r.ok){pc=await r.json();remember(pc);if(route==='pc')draw()}}catch(_){}}
 setInterval(pollPc,2000);
 const old=window.showPage;
 window.showPage=function(id){const was=page.classList.contains('active');Sheet.close();old.apply(this,arguments);if(id!=='settingsPage')return;if(was&&route){open('',true);return}page.dataset.cat='index';draw();load().then(()=>draw())};
 let lang='';setInterval(()=>{const l=typeof uiLang!=='undefined'?uiLang:'';if(l!==lang){lang=l;if(page.classList.contains('active'))load().then(()=>draw())}},1000);
 draw();
}catch(e){console.error(e)}})();
</script>

""";
}
