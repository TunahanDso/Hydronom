"""Standalone bilingual validation report and machine-readable evidence."""
import argparse
import csv
import hashlib
import json
from pathlib import Path

from .mission_validation import analyze, ROOT


def build(source,out):
    from .validation_trials import trials
    data=analyze(source)
    data['synthetic']=trials()
    raw=json.dumps(data,ensure_ascii=False,sort_keys=True,allow_nan=False)
    page=PAGE.replace('PAYLOAD',raw.replace('<',r'\u003c'))
    out.mkdir(parents=True,exist_ok=True)
    (out/'validation.json').write_text(raw,encoding='utf8')
    (out/'Hydronom_P05.html').write_text(page,encoding='utf8')
    rows=[r for g in data['groups'] for r in g.values()]
    with (out/'matched.csv').open('w',newline='',encoding='utf8') as f:
        w=csv.DictWriter(f,fieldnames=list(rows[0]))
        w.writeheader()
        w.writerows(rows)
    files=['validation.json','Hydronom_P05.html','matched.csv']
    manifest=dict(inputs=data['hashes'],producer=data['producer'],source_snapshot=data['source'],
                  code={p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(Path(__file__).parent.glob('*.py'))},
                  outputs={k:hashlib.sha256((out/k).read_bytes()).hexdigest() for k in files})
    (out/'manifest.json').write_text(json.dumps(manifest,indent=2),encoding='utf8')


def main(argv):
    p=argparse.ArgumentParser()
    p.add_argument('--input',type=Path,default=ROOT.parents[1]/'docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/')
    p.add_argument('--output',type=Path,required=True)
    a=p.parse_args(argv)
    if a.input.resolve() in (a.output.resolve(),*a.output.resolve().parents):
        p.error('separate inputs and reports')
    build(a.input,a.output)
    return 0


PAGE="""<!doctype html><html lang="tr"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>Hydronom • P05</title>
<style>
*{box-sizing:border-box}body{margin:auto;max-width:1240px;padding:3vw;color:#ebf3fa;background:#071621;font:15px/1.55 system-ui}
header,nav,.row{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap}
nav{justify-content:flex-start;border-bottom:1px solid #31485a;padding-bottom:16px}h1{font-size:clamp(26px,4vw,46px);line-height:1.15;margin:34px 0 12px}
h2{font-size:19px;margin-top:32px}b,summary{color:#58dfcf}p,label,small{color:#afc5d4}button,select{background:#102838;color:inherit;border:1px solid #34566b;border-radius:7px;padding:10px;font:inherit;max-width:100%}
button,summary{cursor:pointer}button.on{color:#03292e;background:#65e5cf;font-weight:650}
.card{flex:1;min-width:220px;padding:18px;background:#112939;border-radius:10px;align-self:stretch}
strong{font-size:28px;display:block;margin:8px 0}.row{margin:20px 0}.scroll{overflow:auto}
table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums;white-space:nowrap}
td,th{text-align:right;padding:11px 13px;border-bottom:1px solid #2a4354}th{color:#95cfea;font-size:13px;background:#102534}
td:first-child,th:first-child{text-align:left}.track{display:flex;height:15px;background:#193446;border-radius:4px;overflow:hidden;margin:8px 0 16px}
i{background:#57b4f0}em{background:#ffc571}aside{background:#252e31;border-left:3px solid #ffc571;padding:14px;margin:22px 0;color:#ffdda6}
footer{margin:40px 0;color:#8ca8bb;font:12px monospace;overflow-wrap:anywhere}
</style>
<header><b>HYDRONOM &nbsp; / &nbsp; INTELLIGENCE LAB &nbsp; · &nbsp; 05</b><button id="lang">English</button></header>
<div id="intro"></div><nav id="nav"></nav><main id="view"></main>
<script id="data" type="application/json">PAYLOAD</script><script>
const $=id=>document.getElementById(id), d=JSON.parse($('data').textContent)
let tr=true,tab=0,filters={},basis='allocated_wh'
const t=(a,b)=>tr?a:b, arms=['Fixed','Passive','Active'], fields=['family','seed','adt_mode','scenario_id']
const fmt=(n,p=4)=>n==null?'—':typeof n==='number'?n.toLocaleString(tr?'tr-TR':'en-US',{maximumFractionDigits:p}):n
const title=s=>'<h2>'+s+'</h2>',note=s=>'<p>'+s+'</p>'
const card=(a,b,c)=>'<div class="card"><b>'+a+'</b><strong>'+b+'</strong><small>'+c+'</small></div>'
const table=(h,r)=>'<div class="scroll"><table><thead><tr>'+h.map(x=>'<th>'+x+'</th>').join('')+'</tr></thead><tbody>'+r.map(row=>'<tr>'+row.map(v=>'<td>'+fmt(v)+'</td>').join('')+'</tr>').join('')+'</tbody></table></div>'
const sum=x=>x.reduce((a,b)=>a+Number(b),0), mean=x=>sum(x)/x.length
const select=(id,label,options,value)=>'<label>'+label+' <select id="'+id+'">'+options.map(([k,s])=>'<option value="'+k+'" '+(String(k)===String(value)?'selected':'')+'>'+s+'</option>').join('')+'</select></label>'
function draw(){
 document.documentElement.lang=tr?'tr':'en'
 $('lang').textContent=t('English','Türkçe')
 $('intro').innerHTML='<h1>'+t('Öğrenme görevi iyileştirdi mi?','Did learning improve the mission?')+'</h1>'+note(t('135 SIL koşusu · 45 eşleşmiş üçlü · 3 farklı seed','135 SIL runs · 45 matched triples · 3 distinct seeds'))
 $('nav').innerHTML=t(['Görev ve enerji','Geri ödeme','Veri denetimi','Sentetik deneyler'],['Mission & energy','Payback','Data audit','Synthetic trials']).map((x,i)=>'<button class="'+(i===tab?'on':'')+'" onclick="tab='+i+';draw()">'+x+'</button>').join('')
 let html=''
 if(tab===0){
  let labels=t(['Araç','Seed','ADT','Görev'],['Vehicle','Seed','ADT','Mission'])
  html+='<div class="row">'+fields.map((k,i)=>select(k,labels[i],[['',t('Tümü','All')],...[...new Set(d.groups.map(g=>g.Fixed[k]))].map(v=>[v,v])],filters[k])).join('')+'<button onclick="filters={};draw()">'+t('Sıfırla','Reset')+'</button></div>'
  const rows=d.groups.filter(g=>fields.every(k=>!filters[k]||String(g.Fixed[k])===filters[k]))
  const n=rows.length
  if(!n)html+=note(t('Eşleşme yok. Filtreleri sıfırlayın.','No matches. Reset filters.'))
  else{
   const vals=(a,k)=>rows.map(g=>g[a][k]), total=(a,k)=>sum(vals(a,k)),avg=(a,k)=>mean(vals(a,k))
   const pct=k=>fmt(100*(total('Active',k)/total('Fixed',k)-1),2)+'%'
   html+='<div class="row">'+card(t('Tamamlanan görevler','Missions completed'),sum(arms.map(a=>total(a,'mission_completed')))+' / '+3*n,t('Tüm stratejiler','All arms'))+card(t('Konum RMSE değişimi','Position RMSE change'),pct('heldout_pos_rmse_m'),'Active / Fixed')+card(t('Enerji değişimi','Energy change'),pct(basis),'Active / Fixed')+'</div>'
   html+=table([t('Model','Arm'),t('Başarı','Success'),'RMSE (m)','XTE (m)',t('Süre (s)','Time (s)'),t('Çarpışma','Collisions')],arms.map(a=>[a,total(a,'mission_completed')+'/'+n,avg(a,'heldout_pos_rmse_m'),avg(a,'mean_xte_m'),avg(a,'duration_s'),total(a,'collisions')]))
   html+=note(t('RMSE, ilk en fazla 60 örnekteki konum tahmin hatasıdır. XTE görev boyunca rota sapmasıdır. Küçük değer daha iyidir.','RMSE measures position prediction over at most the first 60 samples. XTE measures tracking over the mission. Lower is better.'))
   html+=title(t('Seçilen görevlerde toplam enerji','Total energy for selected missions'))+select('basis',t('Hesap','Basis'),[['allocated_wh',t('Eğitimi oturum başına say','Once per training session')],['energy_wh',t('Yalnızca görev','Mission only')],['full_charge_wh',t('Her koşuya tam maliyet','Full charge per run')]],basis)
   html+=note(t('Mavi görev enerjisi, sarı öğrenme maliyeti. Oturum payı tüm kampanya üzerinden sabittir.','Blue is mission energy, amber is learning cost. Session shares remain fixed across filters.'))
   let max=Math.max(...arms.map(a=>total(a,basis)))
   for(let a of arms){
    let m=total(a,'energy_wh'),e=total(a,basis)
    html+=a+' · '+fmt(m)+' + '+fmt(e-m)+' = '+fmt(e)+' Wh<div class="track"><i style="width:'+100*m/max+'%"></i><em style="width:'+100*(e-m)/max+'%"></em></div>'
   }
   html+='<aside>'+t('Betimsel sonuçlar. Üç seed, görev üstünlüğünü kanıtlamıyor. Aynı seed farklı modlarda tekrar kullanılıyor.','Descriptive only. Three seeds cannot establish mission superiority. Modes reuse seeds.')+'</aside>'
   html+='<details><summary>'+t('Eşleşmiş koşular','Matched rows')+'</summary>'+table(['Family','Seed','ADT','Arm','RMSE m','XTE m','Wh'],rows.flatMap(g=>arms.map(a=>{let r=g[a];return [r.family,String(r.seed),r.adt_mode,a,r.heldout_pos_rmse_m,r.mean_xte_m,r[basis]]})))+'</details>'
  }
  html+=title(t('Tüm kampanya · eşleşmiş farklar','Full campaign · paired differences'))
  html+=note(t('Filtrelerden bağımsız. Her seed için 15 farkın ortalaması alındı. Üç seed ile iki yönlü kesin testin en küçük p değeri 0,25. Testler keşifseldir.','Independent of filters. Each seed averages 15 paired differences. The smallest attainable two-sided p with three seeds is 0.25. Exploratory tests only.'))
  html+=table([t('Aday − referans','Candidate − baseline'),t('Ölçüt','Metric'),'Δ','Min Δ','Max Δ','p'],d.contrasts.filter(r=>['mean_xte_m','heldout_pos_rmse_m','allocated_wh','energy_wh'].includes(r.metric)).map(r=>[r.candidate+' − '+r.reference,r.metric,r.delta,...r.range,r.exact_p]))
 }else if(tab===1){
  html+=title(t('Active ve Fixed · koşullu geri ödeme','Active vs Fixed · conditional payback'))+'<aside>INCONCLUSIVE · '+t('Toplam görev enerjisinde tasarruf yok. Aşağıdaki değerler tekrarlanan aynı görev için varsayımsal.','No aggregate mission saving. Values below assume repetitions of the same mission.')+'</aside>'
  html+=note(t('Eğitim bir kez ödenir. Eğitim maliyetini ortalama görev tasarrufuna bölüp yukarı yuvarlarız. Dakika sütunu kesintisiz kullanım eşdeğeridir. Çizgi tasarruf olmadığını gösterir.','One training charge divided by mean mission saving, rounded up. Minutes are continuous equivalents. A dash means no savings.'))
  html+=table([t('Araç','Family'),'ADT',t('Tasarruf Wh','Saved Wh'),t('Pozitif seed','Positive seeds'),t('Görev','Missions'),t('Dakika','Minutes')],d.payback.map(p=>[p.family,p.mode,p.saving_wh,p.seed_savings.filter(x=>x>0).length+'/3',p.projected_missions,p.projected_minutes]))
 }else if(tab===2){
  html+=title('ObservationDataset')+note(t('CSV’de eksik zorunlu alanlar. Profil özeti kampanya üst verisinde ayrı tutuluyor.','Required fields absent from CSV. Profile digests are separately reported in campaign metadata.'))
  html+=table([t('Alan','Field'),t('Eksik koşu','Missing runs')],Object.entries(d.audit.csv_absent))
  html+='<aside>'+t('Üreticinin örneklerinde gövde eksenindeki ileri hız ve yaw açısal hızı yok. Bu özetlerle model eğitilmedi.','Producer samples lack body surge speed and yaw rate. No model was fitted to these summaries.')+'</aside>'
  html+=note(t('Bildirilen örnek','Declared ticks')+' '+d.audit.declared_ticks+' · '+t('Doğrulanan ham örnek','Verified raw ticks')+' '+fmt(d.audit.observed_ticks))
  html+=note(t('Tüm koşular değerlendirmeye ayrıldı. Üretim kodu eğitim seed’lerini +10.000 ve +20.000 kaydırıyor. Eğitim görevlerinin bağımsızlığı doğrulanamadı.','All runs reserved for evaluation. Producer training seeds use offsets +10,000 and +20,000. Independent training mission lineage remains unverified.'))
 }else{
  let s=d.synthetic
  html+=title(t('Sentetik sistem · 20 ayrı test seed’i','Synthetic plant · 20 independent test seeds'))+note(t('Kütle hatası geçerli kestirimlerde medyandır. İvme MAE tüm testlerin ortalamasıdır.','Mass error is the median for valid estimates. Acceleration MAE averages all tests.'))
  html+=table([t('Yöntem','Method'),t('Geçerli','Valid'),t('Kütle hatası (kg)','Mass error (kg)'),'MAE (m/s²)'],Object.entries(s.metrics).map(([k,v])=>[k,v.valid,v.median_mass_error,fmt(v.mean_mae,7)]))
  html+=title(t('Koşul değişiminde belirsizlik','Uncertainty under shift'))+note(t('Kalibrasyon üst sınırı görev bazlı ortalama mutlak ivme hatasına uygulanır. Hedef kapsama %90.','Calibration upper bound applies to mission mean absolute acceleration error. Target coverage 90%.'))
  html+=table([t('Koşul','Condition'),'MAE (m/s²)',t('Kapsama','Coverage')],Object.entries(s.generalization).map(([k,v])=>[k,v.mean_mae,fmt(100*v.coverage)+'%']))
  html+=title(t('Sapma algılama · %25 kütle artışı','Drift detection · 25% mass increase'))
  html+=table([t('Yöntem','Method'),t('Kaçırılan','Missed'),t('Gecikme (s)','Delay (s)'),t('Ön alarm oranı','Pre-alarm fraction')],['rolling','cusum','page_hinkley','adaptive'].map(k=>{let a=s.detectors.filter(x=>x.case==='mass25'&&x.method===k),b=a.filter(x=>!x.missed);return [k,a.length-b.length+'/10',b.length?mean(b.map(x=>x.delayed_s)):null,mean(a.map(x=>x.pre_alarm_fraction))]}))
  html+=note(t('Yanlış kütle ve yetersiz uyarım örnekleri reddedildi.','Wrong mass and insufficient excitation examples were rejected.'))
 }
 $('view').innerHTML=html+'<footer>HYDRONOM SIL · '+d.producer+'<br>Git snapshot · '+d.source+'</footer>'
 for(let k of fields)if($(k))$(k).onchange=e=>{filters[k]=e.target.value;draw()}
 if($('basis'))$('basis').onchange=e=>{basis=e.target.value;draw()}
}
$('lang').onclick=()=>{tr=!tr;draw()};draw()
</script></html>"""
