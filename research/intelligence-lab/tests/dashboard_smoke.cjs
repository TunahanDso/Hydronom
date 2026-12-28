// Offline JS smoke test with a minimal DOM. Usage: node tests/dashboard_smoke.cjs report.html
const fs=require('node:fs'), assert=require('node:assert/strict')
const html=fs.readFileSync(process.argv[2],'utf8')
const elements={dataset:{textContent:html.split('type="application/json">')[1].split('</script>')[0]}}
const document={documentElement:{},getElementById:id=>elements[id]??={}}
const js=html.split('<script>')[1].split('</script>')[0]
require('node:vm').runInNewContext(js,{document})
assert.match(elements.view.innerHTML,/450/)
elements.lang.onclick()
assert.match(elements.view.innerHTML,/Mission completion/)
elements.next.onclick()
assert.match(elements.matrix.innerHTML,/2 \/ 38/)
for(const [id,value] of Object.entries({family:'Mavera_USV',seed:'1337',learning_arm:'Active',adt_mode:'Shadow',scenario_id:'—'})){
 elements[id].onchange({target:{value}})
}
assert.match(elements.view.innerHTML,/1 \/ 1/)
elements.search.oninput({target:{value:'no-such-value'}})
assert.doesNotMatch(elements.matrix.innerHTML,/Mavera_USV/)
elements.clear.onclick()
assert.match(elements.view.innerHTML,/450/)
assert.match(elements.audit.innerHTML,/0.3515625/)
console.log('AC20 dashboard smoke passed')
