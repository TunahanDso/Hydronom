// Execute offline report logic without a browser. Does not test layout.
const fs=require('node:fs'), vm=require('node:vm'), assert=require('node:assert/strict')
const html=fs.readFileSync(process.argv[2],'utf8')
const elements={data:{textContent:html.split('type="application/json">')[1].split('</script>')[0]}}
const document={documentElement:{},getElementById:id=>elements[id]??={}}
const ctx=vm.createContext({document})
const run=s=>vm.runInContext(s,ctx)
run(html.split('<script>')[1].split('</script>')[0])
const page=()=>elements.view.innerHTML
assert.match(page(),/135 \/ 135/)
assert.match(page(),/7,63%/)
const select=(id,value)=>elements[id].onchange({target:{value}})
select('basis','full_charge_wh')
assert.match(page(),/19,64%/)
select('basis','energy_wh')
assert.match(page(),/1,63%/)
select('seed','9101')
assert.match(page(),/45 \/ 45/)
select('family','Derun_UUV')
select('adt_mode','PredictiveAdvisory')
assert.match(page(),/3 \/ 3/)
select('scenario_id','arazi_multiwp_terrain_slip')
assert.match(page(),/Eşleşme yok/)
elements.lang.onclick()
assert.match(page(),/No matches/)
for (const [idx,label] of [[1,'conditional payback'],[2,'ObservationDataset'],[3,'Synthetic plant']]){
 run('tab='+idx+';draw()')
 assert.ok(page().includes(label))
}
console.log('P05 filters, language, tabs and accounting passed')
