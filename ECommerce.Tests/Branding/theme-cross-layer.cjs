// Opt-in cross-layer QA. Only loopback, synthetic JWT supplied by isolated Kestrel fixture.
const assert = require("node:assert/strict");
const {spawn} = require("node:child_process");
const {once} = require("node:events");
const net = require("node:net");
const path = require("node:path");
const {chromium}=require(process.env.HVAC_PLAYWRIGHT_CORE);
const root=process.env.HVAC_THEME_CROSS_LAYER_ROOT, api=process.env.HVAC_THEME_FIXTURE_ORIGIN;
assert.equal(new URL(api).hostname,"127.0.0.1");
assert.ok(process.env.HVAC_THEME_FIXTURE_JWT);
const ports=async()=>{const s=net.createServer();s.listen(0,"127.0.0.1");await once(s,"listening");const p=s.address().port;await new Promise(r=>s.close(r));return p};
const start=(cwd,args,env)=>spawn(process.execPath,[path.join(cwd,"node_modules","next","dist","bin","next"),...args],{cwd,windowsHide:true,stdio:"inherit",env:{...process.env,NEXT_TELEMETRY_DISABLED:"1",...env}});
async function build(cwd,env){const p=start(cwd,["build"],env);const [code]=await once(p,"exit");assert.equal(code,0)}
async function ready(origin,p){for(let i=0;i<120;i++){if(p.exitCode!==null)throw Error("Next server exited");try{const r=await fetch(origin,{signal:AbortSignal.timeout(1000)});if(r.ok)return}catch{}await new Promise(r=>setTimeout(r,400))}throw Error("Next not ready")}
const getPublic=async()=>{const r=await fetch(api+"/api/storefront-theme");assert.equal(r.status,200);return (await r.json()).data};
(async()=>{
 const adminDir=path.join(root,"hvac-admin"), frontDir=path.join(root,"hvac-fronted");
 const adminPort=await ports(), frontPort=await ports(), admin="http://127.0.0.1:"+adminPort, front="http://127.0.0.1:"+frontPort;
 const ae={NEXT_PUBLIC_API_URL:api+"/api",ADMIN_APP_ORIGIN:admin}, fe={NEXT_PUBLIC_API_BASE_URL:api};
 let a,f,browser;
 try{
  await Promise.all([build(adminDir,ae),build(frontDir,fe)]);
  a=start(adminDir,["start","-H","127.0.0.1","-p",String(adminPort)],ae);
  f=start(frontDir,["start","-H","127.0.0.1","-p",String(frontPort)],fe);
  await Promise.all([ready(admin+"/login",a),ready(front,f)]);
  // Actual admin proxy origin/permission behavior, not mocked.
  assert.equal((await fetch(admin+"/api/backend/admin/storefront-theme")).status,401);
  assert.equal((await fetch(admin+"/api/backend/admin/storefront-theme/draft",{method:"PUT",headers:{"content-type":"application/json"},body:"{}"})).status,403);
  browser=await chromium.launch({channel:"msedge",headless:true});
  const adminContext=await browser.newContext({viewport:{width:1280,height:900},serviceWorkers:"block"});
  const storeContext=await browser.newContext({viewport:{width:390,height:900},serviceWorkers:"block"});
  for(const ctx of [adminContext,storeContext]) await ctx.route("**/*",r=>[admin,front,api].includes(new URL(r.request().url()).origin)?r.continue():r.abort());
  await adminContext.addCookies([{name:"admin_session",value:process.env.HVAC_THEME_FIXTURE_JWT,url:admin}]);
  const panel=await adminContext.newPage(), shop=await storeContext.newPage(); panel.setDefaultTimeout(15000);
  const storefront=async(mode,color)=>{
   const html=await (await fetch(front)).text();
   assert.ok(html.includes('data-theme-mode="'+mode+'"'),"SSR mode "+mode);
   if(mode==="custom")assert.ok(html.includes("--theme-blue:#224466"),"initial SSR override");
   else assert.ok(!html.includes("--theme-blue:#224466"),"no custom SSR override");
   await shop.goto(front,{waitUntil:"domcontentloaded"});
   assert.equal(await shop.locator("html").getAttribute("data-theme-mode"),mode);
   assert.equal(await shop.locator(".category-band").first().evaluate(e=>getComputedStyle(e).backgroundColor),color);
  };
  await storefront("default","rgb(23, 77, 120)");
  await panel.goto(admin+"/settings/storefront-theme");await panel.getByText("Yayında:",{exact:false}).waitFor();
  await panel.getByRole("radio",{name:"Özel tema"}).check();
  const field=panel.locator("#theme-blue-hex");await field.fill("#224466");
  await panel.getByRole("button",{name:"Taslağı kaydet",exact:true}).click();
  await panel.getByText("Taslak kaydedildi. Mağaza değişmedi.",{exact:true}).waitFor();
  assert.equal((await getPublic()).mode,"default");await storefront("default","rgb(23, 77, 120)");
  await panel.getByText("Kaydedilmiş özel temayı tüm ziyaretçilere yayınlamak istiyorum.").click();
  {const received=panel.waitForResponse(r=>r.url().endsWith("/admin/storefront-theme/publish")&&r.request().method()==="POST"); await panel.getByRole("button",{name:"Özel temayı yayınla",exact:true}).click(); const r=await received;const j=await r.json();console.log("actual admin publish",r.status(),j.success,j.data?.activeMode);assert.equal(r.status(),200);assert.equal(j.data.activeMode,"custom");await panel.reload();await panel.getByText("Yayında:",{exact:false}).waitFor();assert.equal(await panel.getByRole("radio",{name:"Özel tema"}).isChecked(),true);}
  assert.equal((await getPublic()).colors["theme-blue"],"#224466");await storefront("custom","rgb(34, 68, 102)");
  await panel.getByRole("radio",{name:"Varsayılan tema"}).check();
  await panel.getByText("Varsayılan tema yayınlanacak; özel taslak silinmeyecek.").click();
  {const received=panel.waitForResponse(r=>r.url().endsWith("/admin/storefront-theme/publish")&&r.request().method()==="POST");await panel.getByRole("button",{name:"Varsayılanı yayınla",exact:true}).click();const r=await received;const j=await r.json();console.log("actual admin default",r.status(),j.success,j.data?.activeMode);assert.equal(r.status(),200);assert.equal(j.data.activeMode,"default");}
  assert.deepEqual((await getPublic()).colors,{});await storefront("default","rgb(23, 77, 120)");
  await panel.reload();await panel.getByRole("radio",{name:"Özel tema"}).check();assert.equal(await field.inputValue(),"#224466");
  await panel.getByText("Kaydedilmiş özel temayı tüm ziyaretçilere yayınlamak istiyorum.").click();
  {const received=panel.waitForResponse(r=>r.url().endsWith("/admin/storefront-theme/publish")&&r.request().method()==="POST"); await panel.getByRole("button",{name:"Özel temayı yayınla",exact:true}).click(); const r=await received;const j=await r.json();console.log("actual admin publish",r.status(),j.success,j.data?.activeMode);assert.equal(r.status(),200);assert.equal(j.data.activeMode,"custom");await panel.reload();await panel.getByText("Yayında:",{exact:false}).waitFor();assert.equal(await panel.getByRole("radio",{name:"Özel tema"}).isChecked(),true);}
  await storefront("custom","rgb(34, 68, 102)");
  console.log("THEME_REAL_PG_KES TREL_NEXT_PROXY_SSR_EDGE_DRAFT_CUSTOM_DEFAULT_REPUBLISH_PASS".replace(" ",""));
 }finally{if(browser)await browser.close();if(a)a.kill();if(f)f.kill()}
})().catch(e=>{console.error(e);process.exitCode=1});
