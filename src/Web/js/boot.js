// boot.js —— 卡片区本地搜索监听 + 启动引导。最后加载。
// ---------- 卡片区本地搜索 ----------
let searchTimer = null;
$('search').addEventListener('input', () => {
  clearTimeout(searchTimer);
  searchTimer = setTimeout(() => {
    const st = stack.length ? stack[stack.length - 1] : null;
    const v = st ? st.view : '';
    const kw = $('search').value.trim();
    if (v === 'detail' || v === 'files') return;
    // 媒体库根 / 库内 / 标签·形式社团页：键入关键字 → 服务端作用域作品搜索；清空 → 恢复原视图
    if (SCOPED_SEARCH_VIEWS.includes(v)) {
      if (kw) scopedWorkSearch(st, kw, ++searchGen);
      else { searchGen++; render(); }
      return;
    }
    if (['works', 'favorites', 'filter', 'genreworks'].includes(v)) drawWorks(curItems);
    else if (lastMap) drawGroups(curItems, lastMap, lastUnit, lastAdd);
  }, 200);
});

// ---------- 启动 ----------
async function boot() {
  applyLayout();
  syncStickyBars();
  buildTabs();
  try {
    const s = await fetch('/api/state').then(r => r.json());
    loginState = { password: s.password !== false, sso: !!s.sso };
    if (s.user) { currentUser = s.user; buildTabs(); }
    if (s.needLogin) { showLogin(true); return; }
  } catch (e) {}
  // 作品搜索的来源下拉要知道 FANBOX 登没登（登了才多出「FANBOX（账号名）」），先取一次再恢复页面
  await loadAccounts();
  // 账号访问的「在服务器上登录」新开的标签页（#/login/<站点>/<站名>）：只跑登录串流，不恢复别的分区
  const login = /^#\/login\/([^/]+)\/(.+)$/.exec(location.hash);
  if (login) { GS.startLogin(decodeURIComponent(login[1]), decodeURIComponent(login[2])); return; }
  restoreFromHash();
}
// 按地址栏哈希恢复：叶子分区直接进入；卡片分区可深链接到具体层级（刷新/分享）
function restoreFromHash() {
  const p = parseHash();
  if (!p) { selectSection('medialib'); return; }
  if (p.key === 'search') { restoreSearch(p); return; }
  if (p.key === 'download') { restoreDownload(p); return; }
  if (p.key === 'watch') { watchTab = p.tab; selectSection('watch'); return; }
  if (!p.root) { selectSection(p.key); return; }
  selectSection(p.key, true);   // 进分区、复位顶栏（先不画根视图），再换成地址栏里的层级
  if (p.stack.length) stack = p.stack;
  rebuildCardHistory();   // 每层补一项历史：深链接打开后「← 返回」逐级退，而不是直接离开网页
  render();
}
// 恢复作品搜索分区：进入分区（同步建好 #srcSel / #sId）后切到对应来源，填回查询词并复跑一次
function restoreSearch(p) {
  selectSection('search');
  if (p.src && p.src !== searchSrc) {
    const sel = $('srcSel');
    if (sel) sel.value = p.src;
    setSearchSource(p.src);
  }
  if (!p.query) return;
  const inp = $('sId');
  if (!inp) return;
  inp.value = p.query;
  history.replaceState({ nav: true }, '', encodeSearchHash());
  runSearchAny();
}
// 恢复下载管理分区：先按常规进入（基线为下载列表），再切到已下载视图
function restoreDownload(p) {
  selectSection('download');
  if (p.dl !== 'downloaded') return;
  dlView = 'downloaded';
  renderDownloadArea();
  history.pushState({ nav: true, dl: 'downloaded' }, '', encodeDlHash());   // 同 navDl 压一层：返回手势回下载列表
}
boot();
