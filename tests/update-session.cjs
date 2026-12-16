// Fresh renderer instances. Session messages come from the synthetic host;
// none of the pages has the request that originally started the download.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');

const latest = {
  currentVersion:'2.1.1', latestVersion:'2.2.0', verified:true, available:true, canDownload:true,
  assetSize:100, assetName:'CoreSpec.exe', versionHistory:[]
};

async function freshPage(browser, errors, width, height) {
  const page = await browser.newPage({viewport:{width,height}});
  page.on('pageerror', error => errors.push(error.stack));
  page.setDefaultTimeout(3500);
  await loadUI(page,true,true,false);
  const el = id => page.locator('#' + id);
  const session = (revision,phase,fields = {}) =>
    page.evaluate(data => pushMessage(data),{type:'update.session',revision,phase,...fields});
  const actions = () => page.evaluate(() => sent.map(m => m.cmd).filter(cmd =>
    ['update.check','update.download','update.cancelDownload','update.apply'].includes(cmd)));
  const buttons = () => page.evaluate(() => [btnCheckUpdate,btnDownloadUpdate,btnApplyUpdate]
    .map(el => !el.disabled && el.getClientRects().length > 0));
  const card = el('aboutUpdateCard');
  const progress = el('aboutUpdateProgressWrap');
  const label = () => el('aboutUpdateProgressText').innerText();
  const about = () => page.locator('.nav-item[data-view=about]').click();
  const checkFit = async () => {
    await card.scrollIntoViewIfNeeded();
    const clipped = await card.evaluate(root => [root,...root.querySelectorAll(
      '.card-head, button, #aboutUpdateStatus, #aboutUpdateProgressWrap, #aboutUpdateProgressText, #aboutUpdateNotice'
    )].filter(node => {
      const r = node.getBoundingClientRect();
      return r.width && (r.left < 0 || r.right > innerWidth || node.scrollWidth > node.clientWidth + 1 ||
        node.scrollHeight > node.clientHeight + 1);
    }).map(node => node.id || node.className));
    assert.deepEqual(clipped,[], 'update card clips content at ' + width);
  };
  return {page,session,actions,buttons,card,progress,label,about,checkFit};
}

async function resumeTransfer(browser, errors) {
  const {page,session,actions,buttons,card,progress,label,about,checkFit} = await freshPage(browser,errors,647,453);
  const busy = [false,false,false];
  const canDownload = [true,true,false];
  const canInstall = [true,false,true];
  const complete = {latest:{...latest,canDownload:false},received:100,total:100};
  const oldProgress = () => page.evaluate(() =>
    pushMessage({type:'update.progress',reqId:'previous-page',received:12,total:100}));

  await session(1,'downloading',{latest,received:40,total:100});
  await about();
  await progress.waitFor();
  assert.match(await label(),/^40%/);
  assert.equal(await progress.getAttribute('aria-valuenow'),'40');
  assert.match(await card.innerText(),/托盘/);
  assert.match(await card.innerText(),/不.*自动安装/);
  // An old host still reports progress but cannot identify a cancellable transfer.
  assert.ok(await page.locator('#btnDownloadUpdate').isDisabled());
  assert.deepEqual(await buttons(),busy);
  await checkFit();

  // Do not accept a conflicting snapshot of the same revision, an earlier
  // revision, or a progress message belonging to the previous document.
  await session(2,'downloading',{received:67,total:100});
  await session(2,'downloading',{received:35,total:100});
  await session(1,'staged',complete);
  await oldProgress();
  assert.match(await label(),/^67%/);
  assert.deepEqual(await buttons(),busy);
  await session(3,'downloading',{received:100,total:100});
  assert.doesNotMatch(await label(),/100%/);
  assert.equal(await progress.getAttribute('aria-valuenow'),'99');
  assert.doesNotMatch(await progress.getAttribute('aria-valuetext'),/100%/);
  assert.match(await card.innerText(),/校验|验证|99%/);
  assert.equal(await page.locator('#btnApplyUpdate').isVisible(),false);
  assert.deepEqual(await buttons(),busy);

  const error = '更新包校验失败，请重新下载。';
  await session(4,'checked',{latest,error});
  assert.ok((await card.innerText()).includes(error));
  assert.equal(await progress.isVisible(),false);
  assert.deepEqual(await buttons(),canDownload);
  await session(3,'downloading',{received:91,total:100});
  assert.equal(await progress.isVisible(),false);
  await session(5,'checking');
  assert.deepEqual(await buttons(),busy);
  const refusal = '发布清单未通过签名校验。';
  await session(6,'checked',{latest:{...latest,verified:false,canDownload:false,trustError:refusal},error:refusal});
  assert.deepEqual(await buttons(),[true,false,false]);
  assert.ok((await card.innerText()).includes(refusal));
  await session(7,'checking');
  await session(8,'checked',{latest});
  assert.deepEqual(await buttons(),canDownload);
  assert.ok(!(await card.innerText()).includes(refusal));
  await session(9,'downloading',{latest,received:70,total:100});
  await session(10,'staged',complete);
  await oldProgress();
  await session(9,'downloading',{received:93,total:100});
  assert.equal(await progress.isVisible(),true);
  assert.match(await label(),/^100%/);
  assert.equal(await progress.getAttribute('aria-valuenow'),'100');
  assert.deepEqual(await buttons(),canInstall);

  await session(11,'applying',complete);
  assert.deepEqual(await buttons(),busy);
  const denied = '无法写入安装目录，请核对目录权限。';
  await session(12,'staged',{...complete,error:denied});
  assert.ok((await card.innerText()).includes(denied));
  assert.deepEqual(await buttons(),canInstall);
  await checkFit();
  await session(13,'applying',complete);
  await session(14,'started',complete);
  await session(12,'staged',{...complete,error:denied});
  assert.deepEqual(await buttons(),busy);
  assert.ok(!(await card.innerText()).includes(denied));
  assert.deepEqual(await actions(),[]);
  await page.close();
}

async function cancelAndRetry(browser, errors) {
  const {page,session,actions,buttons,card,progress,label,about,checkFit} = await freshPage(browser,errors,647,453);
  const download = page.locator('#btnDownloadUpdate');
  const busy = [false,false,false];
  const cancellable = [false,true,false];
  const retry = [true,true,false];
  const transfer = {latest,received:40,total:100,transfer:15};
  // Deliver the original replies only after another transfer owns the card.
  await page.evaluate(() => {
    const original = chrome.webview.postMessage;
    chrome.webview.postMessage = message => {
      if (!['update.download','update.cancelDownload'].includes(message.cmd)) return original(message);
      sent.push(message);
    };
  });
  const lateFailure = (cmd,index) => page.evaluate(([cmd,index]) => {
    const {reqId} = sent.filter(m => m.cmd === cmd)[index];
    pushMessage({type:'reply', reqId, ok:false, message:'上一笔操作已失效'});
  },[cmd,index]);
  const cancellations = () => page.evaluate(() =>
    sent.filter(m => m.cmd === 'update.cancelDownload').map(m => m.payload));

  await session(17,'downloading',transfer);
  await about();
  assert.deepEqual(await buttons(),cancellable);
  assert.match(await download.innerText(),/取消下载/);
  await session(18,'downloading',{received:67,total:100});
  assert.match(await label(),/^67%/);
  await checkFit();
  await download.click();
  assert.deepEqual(await buttons(),busy);
  await download.evaluate(button => button.click());
  assert.deepEqual(await cancellations(),[{transfer:15}]);
  await session(19,'cancelling',{...transfer,received:67});
  await session(18,'downloading',transfer);
  assert.deepEqual(await buttons(),busy);
  assert.match(await card.innerText(),/正在取消/);
  assert.match(await label(),/^67%/);
  await checkFit();
  await session(20,'cancelled',{latest});
  assert.match(await card.innerText(),/已取消下载/);
  assert.equal(await progress.isVisible(),false);
  assert.deepEqual(await buttons(),retry);
  assert.deepEqual(await actions(),['update.cancelDownload']);

  await download.click();
  assert.deepEqual(await buttons(),busy);
  await session(21,'downloading',{...transfer,transfer:21,received:3});
  await lateFailure('update.cancelDownload',0);
  await session(20,'cancelled',{latest});
  assert.deepEqual(await buttons(),cancellable);
  assert.match(await label(),/^3%/);
  assert.doesNotMatch(await card.innerText(),/上一笔操作|已取消下载/);
  const error = '本次下载中断，请重新下载。';
  await session(22,'checked',{latest,error});
  assert.ok((await card.innerText()).includes(error));
  assert.deepEqual(await buttons(),retry);
  await download.click();
  await session(23,'downloading',{...transfer,transfer:23});
  await lateFailure('update.download',0);
  assert.doesNotMatch(await card.innerText(),/上一笔操作|本次下载中断/);
  assert.deepEqual(await buttons(),cancellable);
  await download.click();
  assert.deepEqual(await cancellations(),[{transfer:15},{transfer:23}]);

  // Verification committed just as cancel was clicked. Only the host knows
  // which completed first; a rejected cancel must not discard a valid package.
  await session(24,'staged',{latest:{...latest,canDownload:false}});
  await lateFailure('update.cancelDownload',1);
  assert.deepEqual(await buttons(),[true,false,true]);
  assert.match(await label(),/^100%/);
  assert.doesNotMatch(await card.innerText(),/上一笔操作|已取消下载/);
  assert.deepEqual(await actions(),['update.cancelDownload','update.download','update.download','update.cancelDownload']);
  await page.close();
}

async function resumeCancellation(browser, errors) {
  const {page,session,actions,buttons,card,progress,label,about,checkFit} = await freshPage(browser,errors,647,453);
  await session(27,'cancelling',{latest,transfer:25,received:82,total:100});
  await about();
  await progress.waitFor();
  assert.match(await card.innerText(),/正在取消/);
  assert.match(await label(),/^82%/);
  assert.deepEqual(await buttons(),[false,false,false]);
  await checkFit();
  await session(28,'cancelled',{latest});
  await session(26,'downloading',{latest,transfer:25,received:82,total:100});
  assert.match(await card.innerText(),/已取消下载/);
  assert.doesNotMatch(await card.innerText(),/超时|失败/);
  assert.equal(await progress.isVisible(),false);
  assert.deepEqual(await buttons(),[true,true,false]);
  assert.deepEqual(await actions(),[]);
  await page.close();
}

async function resumeVerified(browser, errors) {
  const {page,session,actions,buttons,card,progress,label,about,checkFit} = await freshPage(browser,errors,744,520);
  const staged = {latest:{...latest,canDownload:false},received:0,total:0};
  await session(1,'staged',staged);
  await about();
  await progress.waitFor();
  assert.match(await label(),/^100%/);
  assert.match(await card.innerText(),/2\.2\.0/);
  assert.deepEqual(await buttons(),[true,false,true]);
  await checkFit();
  assert.deepEqual(await actions(),[]);

  // Hold just this reply until after the authoritative session change.
  await page.evaluate(() => {
    const original = chrome.webview.postMessage;
    chrome.webview.postMessage = message => {
      if (message.cmd !== 'update.apply') return original(message);
      sent.push(message);
      window.finishApply = () => pushMessage({type:'reply',reqId:message.reqId,ok:false,message:'安装未完成'});
    };
  });
  await page.locator('#btnApplyUpdate').click();
  assert.deepEqual(await actions(),['update.apply']);
  assert.deepEqual(await buttons(),[false,false,false]);

  // Verification at installation can invalidate a previously valid download.
  // The package and its old failure must not reappear after a late session.
  const missing = '更新文件已变化或不存在，请重新检查更新。';
  await session(2,'applying',staged);
  await session(3,'checked',{latest:null,error:missing});
  await page.evaluate(() => finishApply());
  await session(1,'staged',staged);
  assert.ok((await card.innerText()).includes(missing));
  assert.equal(await progress.isVisible(),false);
  assert.deepEqual(await buttons(),[true,false,false]);
  assert.equal(await page.locator('#btnApplyUpdate').isVisible(),false);
  assert.deepEqual(await actions(),['update.apply']);
}

(async () => {
  const browser = await chromium.launch({executablePath:process.env.CHROMIUM,args:['--disable-gpu']});
  const errors = [];
  try {
    await resumeTransfer(browser,errors);
    await cancelAndRetry(browser,errors);
    await resumeCancellation(browser,errors);
    await resumeVerified(browser,errors);
    assert.deepEqual(errors,[]);
    console.log('Update session: reconstructed pages, ordered progress, cancellation, retries, verification and explicit install passed');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
