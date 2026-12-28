import json
from html import escape


def render(data, manifest):
    payload = json.dumps([data,manifest],ensure_ascii=False,allow_nan=False).replace('<',r'\u003c')
    return PAGE.replace('LABEL_HERE',escape(data['config']['label'].upper())).replace('DATA_HERE',payload)


PAGE = """<!doctype html><html lang="tr"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>Hydronom · Intelligence Lab</title>
<style>
*{box-sizing:border-box}body{background:#071523;color:#e6f3ff;font:15px/1.55 system-ui;margin:auto;max-width:1420px;padding:3vw}
header,nav,.flex{display:flex;align-items:center;gap:12px;flex-wrap:wrap}header{justify-content:space-between}
b,h2,summary{color:#68e5d6}h1{font-size:clamp(25px,4vw,44px);margin:12px 0}h2{font-size:21px;margin:26px 0 10px}
nav,article,details{border:1px solid #28455e;padding:16px;background:#102339;border-radius:12px;margin:12px 0}
select,button,input{padding:9px;background:#091928;color:#eefaff;border:1px solid #47627a;border-radius:6px;max-width:100%}
button,summary{cursor:pointer}button:hover{border-color:cyan}label{display:grid;gap:4px}small,p,label{color:#adc6db}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,320px),1fr));gap:12px}
article{min-width:0;margin:0}strong{display:block;font-size:26px;color:#fff}.scroll{overflow:auto;max-height:460px}
table{border-collapse:collapse;font:13px/1.6 ui-monospace,monospace;white-space:nowrap;width:100%}
td,th{padding:8px;text-align:left;border-bottom:1px solid #28455e}th{position:sticky;top:0;background:#16314b;color:#ace3ff}
aside{padding:12px;border-left:3px solid #ffc174;background:#302a24;color:#ffdaaa;margin:14px 0}pre{white-space:pre-wrap;overflow-wrap:anywhere}
svg{display:block;width:100%;max-width:480px}details article{margin:8px 0}button:disabled{opacity:.45}
</style><header><b>HYDRONOM &nbsp; / &nbsp; INTELLIGENCE LAB &nbsp; · &nbsp; LABEL_HERE</b><button id="lang">English</button></header>
<div id="top"></div><nav id="filters"></nav><div id="view"></div><div id="matrix"></div><div id="audit"></div>
<script id="dataset" type="application/json">DATA_HERE</script><script>
const el=id=>document.getElementById(id),[d,manifest]=JSON.parse(el('dataset').textContent)
let tr=true,page=0,query='',choice={}
const t=(a,b)=>tr?a:b, esc=x=>String(x??'—').replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;').replaceAll('"','&quot;')
const fmt=x=>typeof x==='number'?Number(x.toPrecision(7)):x
const table=(heads,rows)=>'<div class="scroll"><table><thead><tr>'+heads.map(x=>'<th>'+esc(x)+'</th>').join('')+'</tr></thead><tbody>'+rows.map(row=>'<tr>'+row.map(x=>'<td>'+esc(fmt(x))+'</td>').join('')+'</tr>').join('')+'</tbody></table></div>'
const card=(a,b,c='')=>'<article><b>'+esc(a)+'</b><strong>'+esc(b)+'</strong><small>'+esc(c)+'</small></article>'
const title=x=>'<h2>'+esc(x)+'</h2>', section=(name,html)=>'<details><summary>'+esc(name)+'</summary>'+html+'</details>'
const keys=['family','seed','learning_arm','adt_mode','scenario_id'], val=(r,k)=>String(r[k]??'—')
const uniq=a=>[...new Set(a)], valid=d.rows.filter(r=>!r.errors.length)
const selected=rows=>rows.filter(r=>keys.every(k=>!choice[k]||val(r,k)===choice[k]))
const mean=(rows,k)=>{let x=rows.map(r=>r[k]).filter(x=>typeof x==='number'||typeof x==='boolean');return x.length?fmt(x.reduce((a,b)=>a+Number(b),0)/x.length):null}
const count=(rows,k,v)=>rows.filter(r=>r[k]===v).length
const ratio=(rows,k)=>{let n=rows.filter(r=>r[k]!=null).length;return n?count(rows,k,true)+' / '+n:'—'}
function setup(){
 document.documentElement.lang=tr?'tr':'en'
 el('lang').textContent=t('English','Türkçe')
 el('top').innerHTML='<h1>'+t('Öğrenme ve görev performansı','Learning and mission performance')+'</h1>'+esc(d.config.levels.join(' → '))+' · '+esc(d.config.axis)
 const labels=t(['Araç','Seed','Strateji','ADT modu','Senaryo'],['Vehicle','Seed','Strategy','ADT mode','Scenario'])
 el('filters').innerHTML=keys.map((k,i)=>'<label>'+labels[i]+'<select id="'+k+'"><option value="">'+t('Tümü','All')+'</option>'+uniq(d.rows.map(r=>val(r,k))).sort().map(v=>'<option value="'+esc(v)+'">'+esc(v)+'</option>').join('')+'</select></label>').join('')+'<button id="clear">'+t('Sıfırla','Reset')+'</button><input id="search" aria-label="Search" placeholder="'+t('Tabloda ara','Search table')+'">'
 keys.forEach(k=>{el(k).value=choice[k]||'';el(k).onchange=e=>{choice[k]=e.target.value;page=0;draw()}})
 el('clear').onclick=()=>{choice={};query='';page=0;setup()}
 el('search').value=query;el('search').oninput=e=>{query=e.target.value;page=0;matrix()}
 draw()
}
function matrix(){
 const cols=[...keys,'environment','env_current_east_mps','env_current_north_mps','env_wind_north_mps','split','pos_rmse_m','mean_xte_m','energy_wh','learning_cost_wh','total_cost_wh','outcome','terminal_status','hold_ratio','hold_basis','idle_s','stalled','source','errors']
 const rows=selected(d.rows).map(r=>cols.map(k=>r[k])).filter(a=>a.join(' ').toLowerCase().includes(query.toLowerCase()))
 let pages=Math.max(1,Math.ceil(rows.length/12))
 el('matrix').innerHTML=title(t('Koşul matrisi · koşu bazında','Condition matrix · by run'))+rows.length+' · '+(page+1)+' / '+pages+' <button id="prev">←</button> <button id="next">→</button>'+table(cols,rows.slice(page*12,page*12+12))
 el('prev').disabled=!page;el('next').disabled=page>=pages-1
 el('prev').onclick=()=>{page--;matrix()};el('next').onclick=()=>{page++;matrix()}
}
function curves(rows){
 let plots=[]
 for(let r of rows){
  let a=(r.samples||[]).filter(s=>Number.isFinite(s.simTimeSec)&&Number.isFinite(s.heldOutRmseM))
  if(a.length<2)continue
  let start=a[0].simTimeSec,end=a.at(-1).simTimeSec,peak=a.reduce((m,s)=>Math.max(m,s.heldOutRmseM),0)
  if(end<=start)continue
  let points=a.map(s=>[15+370*(s.simTimeSec-start)/(end-start),100-90*s.heldOutRmseM/(peak||1)].join(',')).join(' ')
  plots.push('<p>'+esc(r.source)+' · '+start+'–'+end+' s · RMSE 0–'+peak+' m</p><svg viewBox="0 0 400 110"><polyline fill="none" stroke="#68e5d6" stroke-width="2" points="'+points+'"/></svg>')
 }
 return plots.join('')||t('Öğrenme eğrisi için zaman serisi yok.','No learning time series available.')
}
function draw(){
 let rows=selected(valid),all=selected(d.rows),missing=Object.keys(d.unavailable).map(k=>[k,all.filter(r=>r[k]==null).length]).filter(x=>x[1])
 let html='<aside>'+t('Doğrulama sorunları (tüm veri)','Validation issues (full dataset)')+' · '+d.issues.length+' &nbsp; / &nbsp; '+t('Seçimde eksik metadata alanı','Metadata fields with gaps in selection')+' · '+missing.length+' · '+t('Eksikler eşleşme güvenini sınırlar.','Missing context limits matching confidence.')+'</aside>'
 const paired=d.observed.pos_rmse_m
 if(!Object.values(choice).some(Boolean)&&paired.lower+paired.equal+paired.higher){
  html+='<p>'+t('Konum RMSE / azalan, aynı, artan','Position RMSE / lower, equal, higher')+' '+[paired.lower,paired.equal,paired.higher].join(' / ')+'</p>'
 }
 html+=section(t('Metadata ve dışlanan kayıtlar','Metadata and exclusions'),table(['Field',t('Eksik','Missing')],missing)+table(['Source','Error'],d.issues))
 html+='<div class="grid">'+card(t('Geçerli koşu','Valid runs'),rows.length+' / '+all.length)+card(t('Eşik başarısı','Threshold passes'),ratio(rows,'passed'))+card(t('Görev tamamlama','Mission completion'),ratio(rows,'mission_completed'))+'</div>'
 html+='<p>'+t('Terminal durumu bilinmeyen','Unknown terminal state')+' '+count(rows,'terminal_known',false)+' · '+t('Kısa deneyde tamamlanmayan','Short incomplete')+' '+count(rows,'outcome','short_incomplete')+' · '+t('Doğrulanmış başarısızlık','Confirmed failure')+' '+count(rows,'outcome','failed')+'</p>'
 html+=t('Terminal bilgisi ve deney sonucu ayrı sayılır.','Terminal coverage and experiment outcomes overlap.')
 let arms=uniq(rows.map(r=>r.learning_arm)).sort((a,b)=>['Fixed','Passive','Active'].indexOf(a)-['Fixed','Passive','Active'].indexOf(b))
 function panel(rs,cols){
  return table([t('Strateji','Strategy'),'N',...cols],arms.map(a=>{let g=rs.filter(r=>r.learning_arm===a);return [a,g.length,...cols.map(k=>mean(g,k))]}).filter(a=>a[1]))
 }
 html+=title(t('Öğrenme · gözlenen ortalamalar','Learning · observed means'))+panel(rows,['pos_rmse_m','vel_rmse_mps','pred_accuracy','learning_cost_wh'])
 html+=title(t('Görev sonuçları · gözlenen ortalamalar','Downstream mission outcomes · observed means'))+panel(rows,['mission_completed','mean_xte_m','distance_traveled_m','energy_wh','total_cost_wh','hold_ratio','idle_s','stalled'])
 html+='<p>'+t('Net maliyet = görev + öğrenme (Wh). AC20 HoldPosition paydası planlanan 45 tick. Sıfır yol duraklama kanıtı değildir. — veri yok.','Net cost = mission + learning (Wh). AC20 HoldPosition uses 45 scheduled ticks. Zero path does not prove a stall. — unavailable.')+' '+t('Sıfır yol','Zero path')+' '+count(rows,'zero_path',true)+'</p>'
 const stats=family=>d.statistics.filter(s=>(!family||s.group[0]===family)&&(!choice.family||s.group[0]===choice.family)&&(!choice.scenario_id||String(s.group[1]??'—')===choice.scenario_id)&&(!choice.adt_mode||d.config.axis==='adt_mode'||s.group.at(-1)===choice.adt_mode))
 const confidence=s=>table(['Group','Metric','N','Test','Δ','95% CI','p','Holm','Status','Reason'],s.map(x=>[x.group.join(' / '),x.metric,x.n,x.test,x.delta,x.ci?.map(fmt).join(' … '),x.p,x.holm,x.status,x.reason]))
 html+=title(t('Araçlar','Vehicles'))+'<p>'+t('Güven testleri tüm seed’leri ve önceden seçili karşılaştırmayı korur. Filtreler Holm ailesini değiştirmez.','Inference retains all seeds and the original contrast. Filters never redefine the Holm family.')+'</p>'
 for(let f of uniq(rows.map(r=>r.family))){
  let g=rows.filter(r=>r.family===f)
  html+='<article><b>'+esc(f)+'</b> · '+g.length+panel(g,['pos_rmse_m','pred_accuracy','mission_completed','mean_xte_m','energy_wh','learning_cost_wh','total_cost_wh'])+curves(g)+section(t('İstatistiksel güven','Statistical confidence'),confidence(stats(f)))+'</article>'
 }
 const rejected=all.filter(r=>r.errors.length)
 if(rejected.length)html+=section(t('Analiz d\u0131\u015f\u0131 g\u00f6zlemler','Excluded observations'),table(['Source','Scenario','Strategy','Terminal','Duration s','XTE m','E Wh','Net Wh','RMSE m','Errors'],rejected.map(r=>[r.source,r.scenario_id,r.learning_arm,r.terminal_status,r.duration_s,r.mean_xte_m,r.energy_wh,r.total_cost_wh,r.pos_rmse_m,r.errors])))
 el('view').innerHTML=html;matrix()
 let n=d.holm_family.size, tests=d.statistics.filter(s=>s.p!=null)
 let summary=uniq(tests.map(s=>s.n)).map(k=>'n='+k+' → min p = '+fmt(2**(1-k))).join(' · ')
 const bound=tests.length&&tests.every(s=>s.best_possible_p>.05/n)
 el('audit').innerHTML=title(t('Holm ailesi · tam analiz','Holm family · full analysis'))+
 '<p>'+t('Tek kontrastta tüm araç, senaryo, sabit mod veya strateji ve ölçüt testleri birlikte düzeltilir. En az 6 seed gerekir. Kesin iki yönlü testte teorik alt sınır 2¹⁻ⁿ. Eşitlikler etkin örneklemi azaltır.','All vehicle, scenario, held mode or strategy and metric tests within one contrast are adjusted together. Minimum 6 seeds. Exact two-sided lower bound 2¹⁻ⁿ. Ties can reduce effective sample size.')+'</p>'+
 (n?summary+' · α / '+n+' = '+fmt(.05/n)+' · min p = '+fmt(Math.min(...tests.map(s=>s.p)))+' · min Holm = '+fmt(Math.min(...tests.map(s=>s.holm))):'—')+
 '<p>'+(bound?t('En iyi durumda bile ham p ilk Holm eşiğini aşıyor. ','Even the smallest attainable p exceeds the first Holm cutoff. '):'')+count(tests,'status','INCONCLUSIVE')+' / '+n+' INCONCLUSIVE · '+t('Anlamlı fark bulunamaması eşdeğerlik göstermez.','Non-significance does not establish equivalence.')+'</p>'+
 section(t('Tüm testler','All tests'),confidence(d.statistics))+
 section(t('Eşleşmiş sonuçlar · tam veri','Matched results · full data'),table(['Metric','Lower','Equal','Higher'],Object.entries(d.observed).map(([k,v])=>[k,v.lower,v.equal,v.higher]))+table(['Baseline','Candidate','ADT','Lower RMSE','Equal','Higher'],d.contrasts))+
 section(t('Kayıt ve yeniden üretim','Audit and reproducibility'),'<pre>'+esc(JSON.stringify({manifest,failures:d.failures,terminal:d.summary.terminal,traces:d.traces},null,2))+'</pre>')
}
el('lang').onclick=()=>{tr=!tr;setup()};setup()
</script></html>"""
