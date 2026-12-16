// Production frontend with a synthetic bridge. No Windows controls, clipboard or system input.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

(async () => {
  const browser = await chromium.launch({args:['--disable-gpu']});
  try {
    const page = await browser.newPage({viewport:{width:1280,height:768}});
    page.setDefaultTimeout(2600);
    const errors = [];
    page.on('pageerror', e => { errors.push(e.stack); console.error(e.message); });
    await require('./ui-fixture.cjs')(page, true);
    const find = selector => page.locator(selector);
    const press = key => page.keyboard.press(key);
    const drawer = find('#inspectorDrawer');
    const checks = () => page.evaluate(() => window.sent.filter(m => m.cmd === 'process.inspect').map(m => m.payload.createTime));
    const isOpen = () => drawer.evaluate(el => el.classList.contains('open'));
    const focus = () => page.evaluate(() => document.activeElement.dataset.key || document.activeElement.id);
    const realCt = '133456789012345679';
    await page.evaluate(ct => {
      sample.processes = Array.from({length:32}, (_,i) => ({
        ...sample.processes[0], key:(567+i) + ':' + ct, pid:567+i, createTime:ct,
        riskLevel:'L2', name: i === 1 ? 'Long-title-'.repeat(20) + '.exe' : 'Demo' + i + '.exe'
      }));
      sample.totalProcessCount = sample.processes.length;
      Object.assign(sample.network, {isElevated:true, perProcessNetStatus:'error', perProcessNetError:'采集通道正被占用，将自动重试。'});
      sample.network.connections = [ct, '0', '133456789012345678'].map((createTime, index) => ({
        createTime, pid:568, processName:'Demo.exe', protocol:'TCP', domain:'WAN', state:'Established',
        localAddress:'127.0.0.1', remoteAddress:'192.0.2.8', remotePort:443, localPort:4870+index
      }));
      fixture['service.list'] = {data:[{name:'DemoService', pid:572, displayName:'Demo', processName:'Demo5.exe', status:'Running', createTime:ct}]};
      fixture['startup.list'] = {data:[]};
      fixture['governance.getState'] = {data:{config:{masterEnabled:false,proBalance:{},smartTrim:{},performanceMode:{},rules:[]},summary:{}}};
      pushFrame(sample);
    },realCt);
    await find('#procSearch').focus();
    await press('ArrowDown');
    assert.equal(await focus(),'567:'+realCt);
    await press('End');
    assert.equal(await focus(),'598:'+realCt);
    await press('PageUp');
    assert.notEqual(await focus(),'598:'+realCt);
    await press('Home');
    await press('ArrowDown');
    await press('Enter');
    assert.equal(await focus(),'inspectorDrawer');
    await drawer.evaluate(el => Promise.all(el.getAnimations().map(a=>a.finished)));
    assert.ok(await page.evaluate(() => mainArea.inert && navRail.inert && btnCloseDrawer.getBoundingClientRect().right < innerWidth));
    assert.deepEqual(await checks(),[realCt]);
    await find('#dtabNet').click();
    await find('#drawerNetReason').getByText(/自动重试/).waitFor();
    assert.equal(await find('#dNetTot').innerText(),'—');
    assert.ok(!await find('#btnDrawerNetElev').isVisible());
    assert.equal(await find('#dNetConnCount').innerText(),'活跃网络连接 (1)');
    await page.evaluate(() => {
      Object.assign(sample.network, {perProcessNetStatus:'active', perProcessNetError:''});
      pushFrame(sample);
    });
    await find('#dNetChartBox').waitFor();
    await page.evaluate(() => pushFrame({frameSeq:22,timestampMs:sample.timestampMs+100,network:{connections:[],focus:null,perProcessNetStatus:'active'},
      pidNetRates:{'568':[1024,2048,24]},pidNetCreateTimes:{'568':'133456789012345679'}},'telemetry.fast'));
    assert.equal(await find('#dNetConnCount').innerText(),'活跃网络连接 (1)');
    assert.equal(await find('#dNetTot').innerText(),'3.1 KB/s');
    assert.equal(await find('#dNetLoop').innerText(),'24 B/s');
    for (const [frameSeq, owner] of [[23,'133456789012345678'],[24,undefined]]) {
      await page.evaluate(([seq,ct]) => pushFrame({frameSeq:seq, pidNetRates:{'568':[100000,200000,40]},
        pidNetCreateTimes: ct ? {'568':ct} : undefined},'telemetry.fast'),[frameSeq,owner]);
      assert.equal(await find('#dNetTot').innerText(),'3.1 KB/s', 'missing or recycled PID accepted');
    }
    await page.evaluate(ct => {
      sample.processes[1].rowState = 'pinned_hold';
      pushFrame(sample);
      pushFrame({frameSeq:25, timestampMs:sample.timestampMs+500, pidNetRates:{'568':[100000,200000,40]},pidNetCreateTimes:{'568':ct}},'telemetry.fast');
    },realCt);
    assert.equal(await find('#dNetTot').innerText(),'300.0 KB/s');
    const chartGap = await find('#dNetSparkDown').evaluate(path => {
      const trace = path.getAttribute('d');
      if (!trace.includes('L') || trace.includes('H')) throw new Error('expected a connected path: ' + trace);
      const last = path.getPointAtLength(path.getTotalLength()).matrixTransform(path.getScreenCTM());
      return path.ownerSVGElement.getBoundingClientRect().right - last.x;
    });
    assert.ok(Math.abs(chartGap) < 1, 'latest network point inset: ' + chartGap);
    await press('Escape');
    assert.equal(await focus(),'568:'+realCt);
    assert.ok(!await page.evaluate(() => mainArea.inert || navRail.inert));
    await press('Enter');
    await find('[data-dtab=overview]').click();
    const hold = find('#actKill');
    await hold.focus();
    await page.keyboard.down('Space');
    await page.waitForTimeout(100);
    await press('Escape');
    await page.waitForTimeout(1250);
    await page.keyboard.up('Space');
    assert.ok(!await isOpen());
    assert.ok(!await page.evaluate(() => sent.some(m => /^process\.terminate/.test(m.cmd))));
    await press('Enter');
    await press('Control+f');
    assert.equal(await focus(),'procSearch');
    assert.ok(!await isOpen());
    await find('[data-view=network]').click();
    const conn = find('#netConnTableBody tr');
    await conn.first().waitFor();
    const before = (await checks()).length;
    await conn.filter({hasText:'4871'}).click();
    assert.equal((await checks()).length,before);
    await conn.filter({hasText:'4870'}).click();
    assert.equal((await checks()).at(-1),realCt);
    await press('Control+k');
    await find('#cmdInput').fill('系统服务');
    await press('Enter');
    const servicePid = find('#serviceTableBody').getByRole('button',{name:/Demo5\.exe.*572/});
    await servicePid.click();
    assert.equal((await checks()).length,before+2);
    assert.equal((await checks()).at(-1),realCt);
    await press('Escape');
    assert.ok(await servicePid.evaluate(b=>b===document.activeElement),'service PID gets focus back');
    await page.setViewportSize({width:744, height:520});
    const edge = await servicePid.evaluate(b => {
      const digits = new Range();
      digits.selectNodeContents(b);
      const reserve = b.getBoundingClientRect().right - digits.getBoundingClientRect().right;
      return reserve + parseFloat(getComputedStyle(b).outlineOffset);
    });
    assert.ok(edge >= 2, 'focus border crosses last digit: ' + edge);
    await page.setViewportSize({width:1280, height:768});
    for (const key of ['Enter','Space']) {
      const count = (await checks()).length;
      await press(key);
      assert.equal((await checks()).length,count+1);
      assert.ok(await isOpen());
      await press('Escape');
      assert.ok(await servicePid.evaluate(b=>b===document.activeElement));
    }
    // The service row still exists but its owning process changed while open.
    await press('Enter');
    await page.evaluate(() => {
      fixture['service.list'].data[0] = { ...fixture['service.list'].data[0], createTime:'133456789012345680', processName:'NewOwner.exe' };
      document.getElementById('btnRefreshStartup').click();
    });
    await find('#serviceTableBody').getByRole('button',{name:/NewOwner/}).waitFor();
    await press('Escape');
    assert.equal(await focus(),'serviceSearch');
    await page.evaluate(() => {
      fixture['service.list'].data[0].pid = 157304;
      document.getElementById('btnRefreshStartup').click();
    });
    await page.setViewportSize({width:744, height:520});
    const longPid = find('#serviceTableBody').getByText('157304', {exact:true});
    await longPid.focus();
    assert.ok(await longPid.evaluate(b=>b.clientWidth >= b.scrollWidth));
    await page.setViewportSize({width:1280, height:768});
    await page.evaluate(() => {
      fixture['service.list'].data[0].createTime = '0';
      document.getElementById('btnRefreshStartup').click();
    });
    await find('#serviceTableBody .service-owner').waitFor({state:'detached'});
    assert.equal(await find('#serviceTableBody .service-pid').innerText(), '157304');
    await find('[data-view=governance]').click();
    await find('[data-gov-tab=rules]').click();
    await page.evaluate(() => {
      fixture['process.ruleTargets'] = {delay:340, data:[{name:'Stale.exe',pid:889}]};
    });
    const add = find('[data-new-rule=Rule]');
    await add.click();
    await find('#govCancel').click();
    await page.evaluate(() => {
      fixture['process.ruleTargets'] = {delay:90,data:[{name:'Beyond200.exe',pid:903}]};
    });
    await add.click();
    await find('.re-target-input').fill('Beyond200.exe');
    await page.waitForTimeout(455);
    assert.match(await find('.re-preview-pill').innerText(),/命中 1 个/);
    await find('#govCancel').click();
    await page.evaluate(() => {fixture['process.ruleTargets']={ok:false};});
    await add.click();
    await find('.re-preview-pill').getByText(/无法预览/).waitFor();
    await find('#govCancel').click();
    await page.emulateMedia({reducedMotion:'reduce'});
    await find('[data-view=overview]').click();
    await find('#procTableBody tr').first().click();
    assert.equal(await drawer.evaluate(el => getComputedStyle(el).animationName),'none');
    await press('Escape');
    assert.deepEqual(errors, []);
    console.log('Keyboard navigation, drawer, hold cancellation, ETW, owner identity, rule candidates, reduced motion passed');
  } finally { await browser.close(); }
})().catch(e => {console.error(e);process.exitCode=1;});
