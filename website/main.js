/* Mountain official website — tiny, dependency-free enhancements. */
(function () {
  'use strict';

  var root = document.documentElement;
  var $ = function (selector, scope) { return (scope || document).querySelector(selector); };
  var $$ = function (selector, scope) { return Array.prototype.slice.call((scope || document).querySelectorAll(selector)); };
  var raf = window.requestAnimationFrame || function (fn) { return window.setTimeout(fn, 16); };
  var reduceMotion = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)') : { matches: false };
  var formatting = typeof Intl !== 'undefined' ? new Intl.NumberFormat('zh-CN') : null;

  root.classList.add('js');

  /* ───────────────────────────── Utilities ───────────────────────────── */
  function clamp(value, min, max) {
    return Math.max(min, Math.min(max, value));
  }

  function el(tag, className, text) {
    var node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = text;
    return node;
  }

  function svgIcon(name, className) {
    var ns = 'http://www.w3.org/2000/svg';
    var svg = document.createElementNS(ns, 'svg');
    var use = document.createElementNS(ns, 'use');
    svg.setAttribute('class', 'icon' + (className ? ' ' + className : ''));
    svg.setAttribute('aria-hidden', 'true');
    use.setAttribute('href', '#' + name);
    svg.appendChild(use);
    return svg;
  }

  var toastTimer = 0;
  function showToast(message) {
    var toast = $('#toast');
    if (!toast) return;
    window.clearTimeout(toastTimer);
    toast.textContent = message;
    toast.classList.add('is-visible');
    toastTimer = window.setTimeout(function () { toast.classList.remove('is-visible'); }, 2200);
  }

  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) {
      return navigator.clipboard.writeText(text).then(function () { return true; }, function () { return legacyCopy(text); });
    }
    return Promise.resolve(legacyCopy(text));
  }

  function legacyCopy(text) {
    var area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.top = '0';
    area.style.left = '-9999px';
    area.style.opacity = '0';
    document.body.appendChild(area);
    area.select();
    var ok = false;
    try { ok = document.execCommand('copy'); } catch (error) { ok = false; }
    area.remove();
    return ok;
  }

  document.addEventListener('click', function (event) {
    var button = event.target.closest ? event.target.closest('[data-copy-target]') : null;
    if (!button) return;
    var target = $(button.getAttribute('data-copy-target'));
    if (!target) return;
    var text = target.textContent.trim();
    if (!text) return;
    var original = button.getAttribute('data-label') || button.textContent.trim();
    button.setAttribute('data-label', original);
    copyText(text).then(function (ok) {
      if (!ok) {
        showToast('复制失败，请手动选择文本后复制');
        return;
      }
      button.textContent = '已复制';
      button.classList.add('is-copied');
      showToast('SHA-256 已复制到剪贴板');
      window.setTimeout(function () {
        button.textContent = original;
        button.classList.remove('is-copied');
      }, 1800);
    });
  });

  /* ────────────────────────────── Header ─────────────────────────────── */
  var header = $('#site-header');
  var menuToggle = $('.menu-toggle');
  var siteNav = $('#site-nav');
  var navLinks = $$('.site-nav a[data-nav-link]');
  var navMap = {};
  navLinks.forEach(function (link) {
    var id = (link.getAttribute('href') || '').replace(/^#/, '');
    if (id) navMap[id] = link;
  });

  function setMenu(open) {
    if (!header || !menuToggle) return;
    header.classList.toggle('nav-open', open);
    menuToggle.setAttribute('aria-expanded', String(open));
    menuToggle.setAttribute('aria-label', open ? '关闭导航菜单' : '打开导航菜单');
    document.body.classList.toggle('menu-open', open);
  }

  if (header && menuToggle && siteNav) {
    menuToggle.addEventListener('click', function () {
      setMenu(!header.classList.contains('nav-open'));
    });
    siteNav.addEventListener('click', function (event) {
      if (event.target.closest && event.target.closest('a')) setMenu(false);
    });
    document.addEventListener('keydown', function (event) {
      if (event.key === 'Escape' && header.classList.contains('nav-open')) {
        setMenu(false);
        menuToggle.focus();
      }
    });
    document.addEventListener('click', function (event) {
      if (header.classList.contains('nav-open') && !header.contains(event.target)) setMenu(false);
    });
    window.addEventListener('resize', function () {
      if (window.innerWidth > 1020) setMenu(false);
    });
  }

  /* ─────────────────────────── Scroll reveals ───────────────────────── */
  var revealItems = $$('[data-reveal]');
  if (!reduceMotion.matches && 'IntersectionObserver' in window) {
    var revealObserver = new IntersectionObserver(function (entries, observer) {
      entries.forEach(function (entry) {
        if (!entry.isIntersecting) return;
        entry.target.classList.add('is-visible');
        observer.unobserve(entry.target);
      });
    }, { rootMargin: '0px 0px -7% 0px', threshold: 0.08 });

    revealItems.forEach(function (item) {
      var rect = item.getBoundingClientRect();
      if (rect.top < window.innerHeight * 0.96 && rect.bottom > 0) {
        item.classList.add('is-visible');
      } else {
        revealObserver.observe(item);
      }
    });
  } else {
    revealItems.forEach(function (item) { item.classList.add('is-visible'); });
  }

  /* ───────────────────────── Product tour tabs ──────────────────────── */
  var tabs = $$('.tour-tab');
  var panels = $$('[data-tour-panel]');

  function activateTab(index, moveFocus) {
    if (!tabs.length) return;
    index = (index + tabs.length) % tabs.length;
    tabs.forEach(function (tab, i) {
      var selected = i === index;
      tab.classList.toggle('is-active', selected);
      tab.setAttribute('aria-selected', String(selected));
      tab.tabIndex = selected ? 0 : -1;
    });
    panels.forEach(function (panel, i) {
      var selected = i === index;
      panel.hidden = !selected;
      panel.classList.toggle('is-active', selected);
    });
    if (moveFocus) tabs[index].focus();
    scheduleFrame();
  }

  tabs.forEach(function (tab, index) {
    tab.addEventListener('click', function () { activateTab(index, false); });
    tab.addEventListener('keydown', function (event) {
      var next = null;
      if (event.key === 'ArrowRight') next = index + 1;
      else if (event.key === 'ArrowLeft') next = index - 1;
      else if (event.key === 'Home') next = 0;
      else if (event.key === 'End') next = tabs.length - 1;
      if (next === null) return;
      event.preventDefault();
      activateTab(next, true);
    });
  });

  /* ──────────────────────── Pointer spotlight ──────────────────────── */
  $$('.spotlight').forEach(function (card) {
    card.addEventListener('pointermove', function (event) {
      if (event.pointerType === 'touch') return;
      var rect = card.getBoundingClientRect();
      card.style.setProperty('--mx', (event.clientX - rect.left).toFixed(0) + 'px');
      card.style.setProperty('--my', (event.clientY - rect.top).toFixed(0) + 'px');
    });
  });

  /* ───────────────────────── Scroll-driven effects ─────────────────── */
  var progressBar = $('.scroll-progress');
  var toTop = $('.to-top');
  var summit = $('#shortcut');
  var parallaxItems = $$('[data-parallax]');
  var parallaxY = new WeakMap();
  var navSections = $$('#experience, #shortcut, #features, #download, #install, #changelog, #faq');
  var activeNavId = '';
  var lastSummit = -1;

  function updateParallax() {
    if (reduceMotion.matches) return;
    var viewport = window.innerHeight || root.clientHeight;
    for (var i = 0; i < parallaxItems.length; i += 1) {
      var item = parallaxItems[i];
      if (item.closest('[hidden]')) continue;
      var speed = parseFloat(item.getAttribute('data-parallax')) || 0;
      var limit = parseFloat(item.getAttribute('data-parallax-max')) || 140;
      var previous = parallaxY.get(item) || 0;
      var rect = item.getBoundingClientRect();
      var rawCenter = rect.top + rect.height / 2 - previous;
      var next = (viewport / 2 - rawCenter) * speed;
      next = clamp(next, -limit, limit);
      parallaxY.set(item, next);
      item.style.setProperty('--parallax-y', next.toFixed(2) + 'px');
    }
  }

  function updateSummit() {
    if (!summit) return;
    if (reduceMotion.matches) return;
    var rect = summit.getBoundingClientRect();
    var travel = rect.height - window.innerHeight;
    var p = travel > 0 ? clamp(-rect.top / travel, 0, 1) : 0;
    if (Math.abs(p - lastSummit) < 0.0004) return;
    lastSummit = p;
    summit.style.setProperty('--j', p.toFixed(4));
  }

  function updateActiveNav(scrollY) {
    var probe = scrollY + window.innerHeight * 0.4;
    var currentId = '';
    navSections.forEach(function (section) {
      var top = section.getBoundingClientRect().top + scrollY;
      if (top <= probe) currentId = section.id;
    });
    if (currentId === activeNavId) return;
    activeNavId = currentId;
    navLinks.forEach(function (link) {
      var isActive = link === navMap[currentId];
      link.classList.toggle('is-active', isActive);
      if (isActive) link.setAttribute('aria-current', 'location');
      else link.removeAttribute('aria-current');
    });
  }

  function updateScrollEffects() {
    var scrollY = window.scrollY || window.pageYOffset || root.scrollTop || 0;
    var viewport = window.innerHeight || root.clientHeight;
    var maxScroll = Math.max(0, root.scrollHeight - viewport);
    var progress = maxScroll > 0 ? clamp(scrollY / maxScroll, 0, 1) : 0;

    if (header) header.classList.toggle('is-scrolled', scrollY > 18);
    if (progressBar) progressBar.style.setProperty('--progress', progress.toFixed(5));
    if (toTop) toTop.hidden = scrollY < 720;

    updateActiveNav(scrollY);
    updateSummit();
    updateParallax();
  }

  var framePending = false;
  function scheduleFrame() {
    if (framePending) return;
    framePending = true;
    raf(function () {
      framePending = false;
      updateScrollEffects();
    });
  }

  window.addEventListener('scroll', scheduleFrame, { passive: true });
  window.addEventListener('resize', scheduleFrame, { passive: true });
  window.addEventListener('load', scheduleFrame);
  if (toTop) {
    toTop.addEventListener('click', function () {
      try { window.scrollTo({ top: 0, behavior: reduceMotion.matches ? 'auto' : 'smooth' }); }
      catch (error) { window.scrollTo(0, 0); }
    });
  }

  /* ───────────────────── Release manifest & history ────────────────── */
  var releaseList = $('#history-list');
  var historyStatus = $('#history-status');
  var historyError = $('#history-error');
  var retryHistory = $('#history-retry');
  var archiveCount = 0;
  var archiveStatusText = '';
  var currentFilter = 'all';

  function setTextFor(key, value) {
    if (value === undefined || value === null) return;
    $$('[data-current="' + key + '"]').forEach(function (node) {
      if (key === 'date' && node.tagName === 'TIME') node.setAttribute('datetime', String(value));
      if (key === 'downloadUrl') return;
      if (key === 'sha256') node.textContent = String(value).toUpperCase();
      else node.textContent = String(value);
    });
  }

  function normalizeDownloadUrl(value) {
    if (!value) return null;
    try {
      var url = new URL(String(value), window.location.href);
      var allowedHosts = [window.location.hostname, 'mountain.dxinfeng.top'];
      var allowedProtocol = url.protocol === 'https:' || ((url.hostname === '127.0.0.1' || url.hostname === 'localhost') && url.protocol === 'http:');
      if (!allowedProtocol || allowedHosts.indexOf(url.hostname) === -1 || url.pathname.indexOf('/downloads/') !== 0) return null;
      return url.pathname + url.search + url.hash;
    } catch (error) {
      return null;
    }
  }

  function applyCurrent(current) {
    if (!current || !current.version) return;
    var view = {
      version: current.version,
      displayVersion: current.displayVersion || ('v' + current.version),
      date: current.date || '',
      sizeText: current.sizeText || '',
      fileName: current.fileName || '',
      sha256: current.sha256 || '',
      summary: current.summary || '',
      notes: Array.isArray(current.notes) ? current.notes : []
    };
    Object.keys(view).forEach(function (key) {
      if (key === 'notes') return;
      setTextFor(key, view[key]);
    });

    var href = normalizeDownloadUrl(current.url || current.downloadUrl);
    if (href) {
      $$('[data-current="downloadUrl"]').forEach(function (link) {
        if (link.tagName !== 'A') return;
        link.setAttribute('href', href);
        if (current.fileName) link.setAttribute('download', current.fileName);
      });
    }

    if (view.notes.length) {
      $$('[data-current-notes]').forEach(function (list) {
        list.textContent = '';
        view.notes.forEach(function (note) { list.appendChild(el('li', '', note)); });
      });
    }

    var summaryNode = $('.release-card__summary');
    if (summaryNode && view.summary) summaryNode.textContent = view.summary;
  }

  function releaseTitle(release) {
    return release.displayVersion || (String(release.tag || release.version || '').charAt(0) === 'v' ? release.tag : 'v' + (release.version || ''));
  }

  function releaseSummary(release) {
    var notes = Array.isArray(release.notes) ? release.notes.filter(Boolean) : [];
    if (!notes.length) return 'Mountain 经典版归档。';
    var summary = notes.slice(0, 2).join('；');
    return summary.replace(/[。.!！]+$/, '') + '。';
  }

  function buildReleaseItem(release, index) {
    var idBase = 'release-' + index + '-' + String(release.version || index).replace(/[^a-z0-9_-]/gi, '-');
    var detailsId = idBase + '-details';
    var shaId = idBase + '-sha';
    var prerelease = Boolean(release.prerelease);
    var title = releaseTitle(release);
    var notes = Array.isArray(release.notes) ? release.notes : [];
    var isWinUI = release.channel === 'winui';
    var series = release.series || (isWinUI ? 'WinUI 3' : 'Tauri 2');

    var article = el('article', 'release-item');
    article.setAttribute('data-prerelease', String(prerelease));
    article.setAttribute('data-release', String(release.version || ''));

    var row = el('div', 'release-row');

    var version = el('div', 'release-version');
    version.appendChild(el('strong', 'release-version__name', title));
    var tags = el('div', 'release-tags');
    tags.appendChild(el('span', 'tag ' + (prerelease ? 'tag--preview' : 'tag--stable'), prerelease ? '预览版' : '稳定版'));
    tags.appendChild(el('span', 'tag tag--classic', isWinUI ? 'WinUI 3' : '经典版'));
    version.appendChild(tags);
    row.appendChild(version);

    var info = el('div', 'release-info');
    info.appendChild(el('p', 'release-summary', releaseSummary(release)));
    var meta = el('div', 'release-meta');
    meta.appendChild(el('span', '', release.date || '—'));
    meta.appendChild(el('span', '', series + ' · x64'));
    meta.appendChild(el('span', '', release.sizeText || ''));
    info.appendChild(meta);
    row.appendChild(info);

    var actions = el('div', 'release-actions');
    var safeUrl = normalizeDownloadUrl(release.url);
    if (safeUrl) {
      var download = el('a', 'release-download');
      download.setAttribute('href', safeUrl);
      if (release.fileName) download.setAttribute('download', release.fileName);
      download.appendChild(svgIcon('i-download'));
      download.appendChild(document.createTextNode('下载'));
      actions.appendChild(download);
    }
    var toggle = el('button', 'release-toggle');
    toggle.type = 'button';
    toggle.setAttribute('aria-expanded', 'false');
    toggle.setAttribute('aria-controls', detailsId);
    toggle.appendChild(el('span', 'release-toggle__label', '详情'));
    toggle.appendChild(svgIcon('i-chevron'));
    actions.appendChild(toggle);
    row.appendChild(actions);
    article.appendChild(row);

    var details = el('div', 'release-details');
    details.id = detailsId;
    details.hidden = true;
    var grid = el('div', 'release-details__grid');

    var notesBlock = el('div', 'release-notes-block');
    notesBlock.appendChild(el('h4', '', '更新内容'));
    if (notes.length) {
      var ul = el('ul');
      notes.forEach(function (note) { ul.appendChild(el('li', '', note)); });
      notesBlock.appendChild(ul);
    } else {
      notesBlock.appendChild(el('p', '', '该版本暂无额外更新说明。'));
    }
    grid.appendChild(notesBlock);

    var fileBlock = el('div', 'release-file');
    fileBlock.appendChild(el('h4', '', '安装包信息'));
    var dl = el('dl');
    var fileRow = el('div');
    fileRow.appendChild(el('dt', '', '文件名'));
    var fileDd = el('dd');
    fileDd.appendChild(el('code', '', release.fileName || '—'));
    fileRow.appendChild(fileDd);
    dl.appendChild(fileRow);

    var platformRow = el('div');
    platformRow.appendChild(el('dt', '', '架构'));
    platformRow.appendChild(el('dd', '', 'Windows x64 · ' + series + (isWinUI ? '' : ' 经典版')));
    dl.appendChild(platformRow);

    var shaRow = el('div');
    shaRow.appendChild(el('dt', '', 'SHA-256'));
    var shaDd = el('dd');
    var hashWrap = el('div', 'release-hash');
    var shaCode = el('code', '', String(release.sha256 || '').toUpperCase());
    shaCode.id = shaId;
    hashWrap.appendChild(shaCode);
    var copyButton = el('button', 'copy-button copy-button--release', '复制');
    copyButton.type = 'button';
    copyButton.setAttribute('data-copy-target', '#' + shaId);
    copyButton.setAttribute('aria-label', '复制 ' + title + ' 安装包的 SHA-256');
    hashWrap.appendChild(copyButton);
    shaDd.appendChild(hashWrap);
    shaRow.appendChild(shaDd);
    dl.appendChild(shaRow);
    fileBlock.appendChild(dl);

    var sourceUrl = String(release.sourceUrl || '');
    if (sourceUrl.indexOf('https://github.com/Hello-1660/mountain/releases/') === 0) {
      var source = el('a', 'release-source');
      source.href = sourceUrl;
      source.target = '_blank';
      source.rel = 'noopener noreferrer';
      source.appendChild(document.createTextNode('在 GitHub 查看此版本'));
      source.appendChild(svgIcon('i-external'));
      fileBlock.appendChild(source);
    }
    grid.appendChild(fileBlock);
    details.appendChild(grid);
    article.appendChild(details);

    return article;
  }

  function setFilter(filter) {
    currentFilter = filter === 'stable' || filter === 'preview' ? filter : 'all';
    $$('.filter-button').forEach(function (button) {
      var active = button.getAttribute('data-filter') === currentFilter;
      button.classList.toggle('is-active', active);
      button.setAttribute('aria-pressed', String(active));
    });
    var shown = 0;
    $$('.release-item', releaseList).forEach(function (item) {
      var pre = item.getAttribute('data-prerelease') === 'true';
      var visible = currentFilter === 'all' || (currentFilter === 'preview' && pre) || (currentFilter === 'stable' && !pre);
      item.hidden = !visible;
      if (visible) shown += 1;
    });
    if (historyStatus) {
      if (!archiveCount) historyStatus.textContent = archiveStatusText;
      else if (shown === archiveCount) historyStatus.textContent = archiveStatusText;
      else historyStatus.textContent = '已筛选：显示 ' + (formatting ? formatting.format(shown) : shown) + ' / ' + archiveCount + ' 个历史版本。';
    }
    scheduleFrame();
  }

  function renderArchive(archive) {
    if (!releaseList) return;
    releaseList.textContent = '';
    archiveCount = archive.length;
    var fragment = document.createDocumentFragment();
    archive.forEach(function (release, index) {
      fragment.appendChild(buildReleaseItem(release, index));
    });
    releaseList.appendChild(fragment);

    var stable = 0;
    var preview = archive.filter(function (release) {
      if (release.prerelease) return true;
      stable += 1;
      return false;
    }).length;

    var counts = { all: archive.length, stable: stable, preview: preview };
    $$('[data-filter-count]').forEach(function (node) {
      var key = node.getAttribute('data-filter-count');
      node.textContent = String(counts[key] || 0);
    });

    archiveStatusText = archive.length
      ? '已加载 ' + archive.length + ' 个历史版本 · 均来自 Mountain 官方发布记录。'
      : '暂无历史版本。';
    setFilter('all');
    if (historyError) historyError.hidden = true;
    scheduleFrame();
  }

  function showHistoryError() {
    if (!releaseList) return;
    releaseList.textContent = '';
    releaseList.hidden = true;
    if (historyError) historyError.hidden = false;
    if (historyStatus) historyStatus.textContent = '';
    archiveCount = 0;
  }

  function loadSiteData() {
    if (!releaseList) return Promise.resolve();
    if (historyError) historyError.hidden = true;
    releaseList.hidden = false;
    if (historyStatus) historyStatus.textContent = '正在读取版本清单…';
    return fetch('releases.json', { cache: 'no-store' })
      .then(function (response) {
        if (!response.ok) throw new Error('HTTP ' + response.status);
        return response.json();
      })
      .then(function (data) {
        if (!data || typeof data !== 'object') throw new Error('Invalid release manifest');
        applyCurrent(data.current || null);
        renderArchive(Array.isArray(data.archive) ? data.archive : []);
      })
      .catch(function () {
        showHistoryError();
      });
  }

  if (releaseList) {
    loadSiteData();
    if (retryHistory) {
      retryHistory.addEventListener('click', function () {
        if (historyStatus) historyStatus.textContent = '正在重新读取版本清单…';
        loadSiteData();
      });
    }
    releaseList.addEventListener('click', function (event) {
      var toggle = event.target.closest ? event.target.closest('.release-toggle') : null;
      if (!toggle) return;
      var details = document.getElementById(toggle.getAttribute('aria-controls'));
      if (!details) return;
      var expanded = toggle.getAttribute('aria-expanded') === 'true';
      toggle.setAttribute('aria-expanded', String(!expanded));
      details.hidden = expanded;
      var label = $('.release-toggle__label', toggle);
      if (label) label.textContent = expanded ? '详情' : '收起';
      scheduleFrame();
    });
  }

  $$('.filter-button').forEach(function (button) {
    button.addEventListener('click', function () {
      setFilter(button.getAttribute('data-filter'));
    });
  });

  $$('[data-year]').forEach(function (node) { node.textContent = String(new Date().getFullYear()); });

  if (reduceMotion.addEventListener) {
    reduceMotion.addEventListener('change', function () {
      if (reduceMotion.matches && summit) summit.style.removeProperty('--j');
      parallaxY = new WeakMap();
      parallaxItems.forEach(function (item) { item.style.removeProperty('--parallax-y'); });
      scheduleFrame();
    });
  }

  /* First paint + fallback for very old browsers without rAF throttling. */
  scheduleFrame();
})();
