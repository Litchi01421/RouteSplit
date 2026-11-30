/* RouteSplit core UI: state, i18n, shell, dashboard, settings, wizard */
(function () {
  "use strict";

  var RT = window.RT = window.RT || {};
  RT.boot = {};
  try { RT.boot = JSON.parse(document.body.getAttribute("data-boot") || "{}"); } catch (e) { RT.boot = {}; }
  RT.lang = RT.boot.language === "en-US" ? "en-US" : "zh-CN";
  RT.state = null;
  RT.page = "dashboard";
  RT.ui = { targetFilter: "all", targetQuery: "", engineKind: "all", logLevel: "", logQuery: "" };
  RT.routesData = null;
  RT.logs = { entries: [], after: 0, live: true, auto: true, loaded: false };
  RT.busy = {};
  RT.actions = {};
  RT.forms = {};
  RT.modal = null;
  RT.dirty = false;
  RT.lastRefresh = 0;
  RT.failCount = 0;
  RT.lastUserScroll = 0;

  /* ---------------- i18n ---------------- */
  RT.t = function (key, vars) {
    var dict = window.RT_I18N[RT.lang] || window.RT_I18N["zh-CN"];
    var text = dict[key];
    if (text == null) text = (window.RT_I18N["zh-CN"] || {})[key];
    if (text == null) text = key;
    if (vars) {
      Object.keys(vars).forEach(function (k) {
        text = text.split("{" + k + "}").join(String(vars[k]));
      });
    }
    return text;
  };

  RT.esc = function (s) {
    return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  };

  RT.attr = function (s) { return RT.esc(s); };

  /* ---------------- api ---------------- */
  function ApiError(status, code, message) {
    this.status = status; this.code = code; this.message = message;
  }
  ApiError.prototype = Object.create(Error.prototype);

  RT.api = function (path, opts) {
    opts = opts || {};
    var headers = { "X-RT-Token": RT.boot.token || "" };
    var init = { method: opts.method || "GET", headers: headers, cache: "no-store" };
    if (opts.body !== undefined) {
      headers["Content-Type"] = "application/json; charset=utf-8";
      init.body = JSON.stringify(opts.body);
    }
    return fetch(path, init).then(function (res) {
      return res.text().then(function (text) {
        var data = null;
        try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
        if (!res.ok || (data && data.ok === false)) {
          var code = data && (data.error || (data.errors && data.errors[0])) || ("http." + res.status);
          var msg = data && data.message || code;
          var err = new ApiError(res.status, code, msg);
          err.data = data;
          err.errors = data && data.errors;
          throw err;
        }
        return data;
      });
    });
  };

  RT.errorText = function (err) {
    if (!err) return RT.t("error.unknown");
    if (!err.code) return RT.t("error.network");
    if (err.errors && err.errors.length) {
      return err.errors.map(function (code) {
        var k = "config." + code;
        var v = RT.t(k);
        return v === k ? code : v;
      }).join("，");
    }
    var code = err.code || "";
    var key = "error." + code;
    var text = RT.t(key);
    if (text !== key) return text;
    if (code.indexOf("config.") === 0) {
      var ck = "config." + code.substring(7);
      var ct = RT.t(ck);
      if (ct !== ck) return ct;
    }
    if (code.indexOf("backup.") === 0) return err.message || RT.t("error.unknown");
    return err.message || RT.t("error.unknown");
  };

  RT.run = function (promise, opts) {
    opts = opts || {};
    return promise.then(function (data) {
      if (opts.toast) RT.toast(opts.toast, "ok");
      if (opts.done) opts.done(data);
      return data;
    }).catch(function (err) {
      RT.toast(RT.errorText(err), "err");
      if (opts.failed) opts.failed(err);
    });
  };

  /* ---------------- formatting ---------------- */
  RT.fmtNum = function (n) {
    n = Number(n || 0);
    return n.toLocaleString(RT.lang === "zh-CN" ? "zh-CN" : "en-US");
  };
  RT.fmtTime = function (s) {
    if (!s) return "—";
    return String(s).replace("T", " ");
  };
  RT.fmtLocal = function (d) {
    function p(n) { return (n < 10 ? "0" : "") + n; }
    return d.getFullYear() + "-" + p(d.getMonth() + 1) + "-" + p(d.getDate()) + " " +
      p(d.getHours()) + ":" + p(d.getMinutes()) + ":" + p(d.getSeconds());
  };
  RT.parseTime = function (s) {
    if (!s) return null;
    var d = new Date(String(s).replace(" ", "T"));
    return isNaN(d.getTime()) ? null : d;
  };
  RT.fmtAgo = function (s) {
    var d = RT.parseTime(s);
    if (!d) return RT.t("common.never");
    var sec = Math.max(0, Math.floor((Date.now() - d.getTime()) / 1000));
    if (sec < 10) return RT.t("common.justNow");
    if (sec < 60) return sec + RT.t("common.seconds") + RT.t("common.ago");
    var min = Math.floor(sec / 60);
    if (min < 60) return min + RT.t("common.minutes") + RT.t("common.ago");
    var hr = Math.floor(min / 60);
    if (hr < 48) return hr + RT.t("common.hours") + RT.t("common.ago");
    return Math.floor(hr / 24) + "d " + RT.t("common.ago");
  };
  RT.fmtDur = function (sec) {
    sec = Number(sec || 0);
    if (sec < 60) return sec + RT.t("common.seconds");
    var m = Math.floor(sec / 60);
    if (m < 60) return m + RT.t("common.minutes");
    var h = Math.floor(m / 60);
    return h + RT.t("common.hours") + " " + (m % 60) + RT.t("common.minutes");
  };
  RT.gatewayLabel = function (g) {
    return g === "MainGateway" ? RT.t("common.main") : (g === "SecondaryGateway" ? RT.t("common.secondary") : RT.t("common.auto"));
  };
  RT.gatewayShort = function (g) { return g === "MainGateway" ? "主" : "次"; };
  RT.typeLabel = function (t) { return RT.t("targets.type." + (t || "domain")); };
  RT.statusBadge = function (status) {
    var cls = "gray";
    var s = status || "Pending";
    if (s === "Success" || s === "Applied" || s === "Cleared") cls = "ok";
    else if (s === "Partial" || s === "Pending" || s === "NoConnections" || s === "MatchOnly" || s === "FallbackMain") cls = "warn";
    else if (s === "Failed" || s === "GatewayDown") cls = "err";
    else if (s === "Excluded" || s === "WildcardLive") cls = "info";
    else if (s === "ProcessStopped" || s === "Paused") cls = "gray";
    var key = "status." + s;
    var label = RT.t(key);
    if (label === key) label = s;
    return '<span class="badge ' + cls + '">' + RT.esc(label) + "</span>";
  };
  RT.modeLabel = function (mode) {
    var key = "dash.mode." + (mode || "stopped");
    var label = RT.t(key);
    return label === key ? (mode || "—") : label;
  };
  RT.modeBadge = function (mode) {
    var cls = mode === "etw" ? "ok" : (mode === "polling" ? "warn" : (mode === "configInvalid" ? "err" : "gray"));
    return '<span class="badge ' + cls + '"><span class="dot"></span>' + RT.esc(RT.modeLabel(mode)) + "</span>";
  };
  RT.sourceLabel = function (source) {
    if (!source) return RT.t("routes.source.unknown");
    if (source.indexOf("target:") === 0) return RT.t("routes.source.target");
    if (source.indexOf("process:") === 0) return RT.t("routes.source.process");
    if (source.indexOf("exclude") === 0) return RT.t("routes.source.exclude");
    if (source.indexOf("dns") === 0) return RT.t("routes.source.dns");
    return RT.t("routes.source.manual");
  };
  RT.sourceClass = function (source) {
    if (!source) return "";
    if (source.indexOf("target:") === 0) return "target";
    if (source.indexOf("process:") === 0) return "process";
    if (source.indexOf("exclude") === 0) return "exclude";
    if (source.indexOf("dns") === 0) return "dns";
    return "";
  };

  /* ---------------- toast ---------------- */
  RT.toast = function (message, type) {
    var root = document.getElementById("toast-root");
    if (!root) return;
    type = type || "info";
    var icons = { ok: "i-check", err: "i-alert", warn: "i-alert", info: "i-info" };
    var el = document.createElement("div");
    el.className = "toast " + type;
    el.innerHTML = '<svg class="icon"><use href="#' + (icons[type] || "i-info") + '"/></svg><div class="spacer">' + RT.esc(message) + "</div>";
    root.appendChild(el);
    setTimeout(function () {
      el.style.transition = "opacity .2s, transform .2s";
      el.style.opacity = "0";
      el.style.transform = "translateY(6px)";
      setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 220);
    }, type === "err" ? 5200 : 3200);
  };

  /* ---------------- modal ---------------- */
  RT.openModal = function (opts) {
    RT.closeModal();
    var root = document.getElementById("modal-root");
    var size = opts.size ? " " + opts.size : "";
    var footer = opts.footer === false ? "" : '<div class="modal-foot">' + (opts.footer || '<div class="spacer"></div><button class="btn" data-action="modal-close">' + RT.t("common.close") + "</button>") + "</div>";
    root.innerHTML =
      '<div class="modal-overlay" data-modal-overlay>' +
        '<div class="modal' + size + '" role="dialog" aria-modal="true">' +
          '<div class="modal-head"><div><h3>' + (opts.title || "") + "</h3>" + (opts.sub ? "<p>" + opts.sub + "</p>" : "") + "</div>" +
          '<button class="icon-btn" data-action="modal-close" title="' + RT.attr(RT.t("common.close")) + '"><svg class="icon"><use href="#i-x"/></svg></button></div>' +
          '<div class="modal-body">' + (opts.body || "") + "</div>" + footer +
        "</div>" +
      "</div>";
    RT.modal = { opts: opts, root: root };
    document.body.classList.add("modal-open");
    var overlay = root.querySelector("[data-modal-overlay]");
    overlay.addEventListener("mousedown", function (e) { if (e.target === overlay && opts.closeOnOverlay !== false) RT.closeModal(); });
    if (opts.onOpen) setTimeout(function () { opts.onOpen(root); }, 0);
    return root;
  };
  RT.closeModal = function () {
    var root = document.getElementById("modal-root");
    if (root) root.innerHTML = "";
    RT.modal = null;
    document.body.classList.remove("modal-open");
  };
  RT.confirm = function (opts) {
    return new Promise(function (resolve) {
      RT.openModal({
        size: "sm",
        title: opts.title || RT.t("common.confirm"),
        body: '<div class="muted" style="line-height:1.65;white-space:pre-wrap">' + RT.esc(opts.message || "") + "</div>",
        footer: '<div class="spacer"></div><button class="btn" data-action="modal-close">' + RT.t("common.cancel") + "</button>" +
          '<button class="btn ' + (opts.danger ? "btn-danger" : "btn-primary") + '" data-action="confirm-ok">' + RT.esc(opts.confirmText || RT.t("common.confirm")) + "</button>",
        onOpen: function () {
          var btn = document.querySelector('[data-action="confirm-ok"]');
          if (btn) btn.addEventListener("click", function () { RT.closeModal(); resolve(true); }, { once: true });
        }
      });
      var overlay = document.querySelector("[data-modal-overlay]");
      if (overlay) overlay.addEventListener("mousedown", function (e) { if (e.target === overlay) resolve(false); });
      var closeBtn = document.querySelector(".modal-head [data-action='modal-close']");
      if (closeBtn) closeBtn.addEventListener("click", function () { resolve(false); }, { once: true });
    });
  };
  RT.copy = function (text) {
    text = String(text == null ? "" : text);
    if (navigator.clipboard && window.isSecureContext) {
      navigator.clipboard.writeText(text).then(function () { RT.toast(RT.t("common.copiedToClipboard"), "ok"); }, function () { RT.fallbackCopy(text); });
    } else RT.fallbackCopy(text);
  };
  RT.fallbackCopy = function (text) {
    try {
      var ta = document.createElement("textarea");
      ta.value = text; ta.style.position = "fixed"; ta.style.opacity = "0";
      document.body.appendChild(ta); ta.focus(); ta.select();
      document.execCommand("copy"); document.body.removeChild(ta);
      RT.toast(RT.t("common.copiedToClipboard"), "ok");
    } catch (e) { RT.toast(RT.t("common.copyFailed"), "err"); }
  };

  /* ---------------- nav / shell ---------------- */
  var NAV = [
    { page: "dashboard", icon: "i-dash", key: "nav.dashboard" },
    { page: "targets", icon: "i-target", key: "nav.targets", badge: "targets" },
    { page: "excludes", icon: "i-shield", key: "nav.excludes", badge: "excludes" },
    { page: "engine", icon: "i-engine", key: "nav.engine" },
    { page: "routes", icon: "i-route", key: "nav.routes", badge: "routes" },
    { page: "logs", icon: "i-log", key: "nav.logs" },
    { page: "settings", icon: "i-settings", key: "nav.settings" }
  ];

  RT.renderNav = function () {
    var nav = document.getElementById("nav");
    var s = RT.state;
    nav.innerHTML = NAV.map(function (item) {
      var badge = "";
      if (item.badge && s) {
        var n = item.badge === "targets" ? s.counts.targets : (item.badge === "excludes" ? s.counts.excludes : s.counts.routes);
        if (n > 0) badge = '<span class="nav-badge">' + RT.fmtNum(n) + "</span>";
      }
      return '<button class="nav-item' + (RT.page === item.page ? " active" : "") + '" data-action="nav" data-page="' + item.page + '">' +
        '<svg class="icon nav-icon"><use href="#' + item.icon + '"/></svg><span class="nav-label">' + RT.t(item.key) + "</span>" + badge + "</button>";
    }).join("");
  };

  RT.pageMeta = function () {
    var titles = {
      dashboard: ["dash.title", "dash.sub"],
      targets: ["targets.title", "targets.sub"],
      excludes: ["excludes.title", "excludes.sub"],
      engine: ["engine.title", "engine.sub"],
      routes: ["routes.title", "routes.sub"],
      logs: ["logs.title", "logs.sub"],
      settings: ["settings.title", "settings.sub"]
    };
    var meta = titles[RT.page] || ["dash.title", "dash.sub"];
    return { title: RT.t(meta[0]), sub: RT.t(meta[1]) };
  };

  RT.renderShell = function () {
    var meta = RT.pageMeta();
    document.getElementById("page-title").textContent = meta.title;
    document.getElementById("page-sub").textContent = meta.sub;
    RT.renderNav();
    var s = RT.state;
    var svc = document.getElementById("svc-badge");
    var side = document.getElementById("side-engine");
    var sideText = side.querySelector(".engine-pill-text");
    if (s) {
      var svcState = s.system && s.system.service ? s.system.service.state : "unknown";
      var svcLabel = RT.t("service.state." + svcState);
      svc.className = "svc-badge" + (svcState === "running" ? "" : (svcState === "standalone" ? " warn" : " err"));
      svc.querySelector("span:last-child").textContent = RT.t("common.service") + " · " + svcLabel;
      var running = s.engine && s.engine.running;
      side.className = "engine-pill" + (running ? " on" : (s.configReady ? " warn" : ""));
      sideText.textContent = (running ? RT.t("common.running") : RT.t("common.stopped")) + " · " + RT.modeLabel(s.engine.mode);
      document.getElementById("side-version").textContent = "v" + (s.version || "1.0.0");
    }
    document.getElementById("btn-lang").textContent = RT.lang === "zh-CN" ? "EN" : "中文";
  };

  /* ---------------- render ---------------- */
  /* Recursive DOM morph: keep nodes (and delegated listeners) instead of
     replacing the whole page every refresh tick. */
  RT.morphNode = function (oldNode, newNode) {
    if (!oldNode || !newNode) return newNode;
    if (oldNode.nodeType !== newNode.nodeType || oldNode.nodeName !== newNode.nodeName) {
      // Clone: newNode belongs to the temporary holder; moving it out mutates
      // the holder's live childNodes list and can skip/misalign siblings.
      var replacement = newNode.cloneNode(true);
      oldNode.parentNode.replaceChild(replacement, oldNode);
      return replacement;
    }
    if (oldNode.nodeType === 3 || oldNode.nodeType === 8) {
      if (oldNode.nodeValue !== newNode.nodeValue) oldNode.nodeValue = newNode.nodeValue;
      return oldNode;
    }
    var el = oldNode, nel = newNode, i, a;
    for (i = 0; i < nel.attributes.length; i++) {
      a = nel.attributes[i];
      if (a.name === "value" || a.name === "checked" || a.name === "selected") continue;
      if (el.getAttribute(a.name) !== a.value) el.setAttribute(a.name, a.value);
    }
    for (i = el.attributes.length - 1; i >= 0; i--) {
      a = el.attributes[i];
      if (a.name === "value" || a.name === "checked" || a.name === "selected") continue;
      if (!nel.hasAttribute(a.name)) el.removeAttribute(a.name);
    }
    var tag = el.tagName;
    if (tag === "INPUT") {
      var type = (el.type || "").toLowerCase();
      if (type === "checkbox" || type === "radio") {
        if (document.activeElement !== el && el.checked !== nel.checked) el.checked = nel.checked;
      } else if (document.activeElement !== el && el.value !== nel.value) {
        el.value = nel.value;
      }
      return el;
    }
    if (tag === "TEXTAREA") {
      if (document.activeElement !== el && el.value !== nel.value) el.value = nel.value;
      return el;
    }
    if (tag === "SELECT") {
      RT.morphChildren(el, nel);
      if (document.activeElement !== el && el.value !== nel.value) el.value = nel.value;
      return el;
    }
    RT.morphChildren(el, nel);
    return el;
  };
  RT.morphChildren = function (oldParent, newParent) {
    // Snapshot both lists: replaceChild/appendChild mutate the live NodeLists
    // and index-based iteration would otherwise skip or duplicate siblings.
    var oldKids = Array.prototype.slice.call(oldParent.childNodes);
    var newKids = Array.prototype.slice.call(newParent.childNodes);
    var i, n = Math.min(oldKids.length, newKids.length);
    for (i = 0; i < n; i++) {
      var oldNode = oldKids[i], newNode = newKids[i];
      if (oldNode.nodeName !== newNode.nodeName) oldParent.replaceChild(newNode.cloneNode(true), oldNode);
      else RT.morphNode(oldNode, newNode);
    }
    for (i = oldKids.length - 1; i >= newKids.length; i--) oldParent.removeChild(oldKids[i]);
    for (i = oldKids.length; i < newKids.length; i++) oldParent.appendChild(newKids[i].cloneNode(true));
  };
  RT.renderPage = function (force) {
    var content = document.getElementById("content");
    var fn = window.Pages && window.Pages[RT.page];
    if (!fn) { content.innerHTML = '<div class="empty">' + RT.t("common.loading") + "</div>"; return; }
    var active = document.activeElement;
    var activeId = active && active.id ? active.id : null;
    var selStart = null, selEnd = null;
    try { if (active && active.selectionStart != null) { selStart = active.selectionStart; selEnd = active.selectionEnd; } } catch (e) { }
    var scrollTop = content.scrollTop;
    var atBottom = content.scrollHeight - content.scrollTop - content.clientHeight <= 2;
    var markup = '<div class="content-inner">' + fn() + "</div>";
    var full = force || RT._renderedPage !== RT.page || !content.firstChild;
    if (full) {
      content.innerHTML = markup;
    } else {
      var holder = document.createElement("div");
      holder.innerHTML = markup;
      RT.morphChildren(content, holder);
    }
    RT._renderedPage = RT.page;
    if (activeId) {
      var again = document.getElementById(activeId);
      if (again && again.focus) {
        try {
          again.focus({ preventScroll: true });
          if (selStart != null && again.setSelectionRange) again.setSelectionRange(selStart, selEnd);
        } catch (e) { }
      }
    }
    function restoreScroll() {
      var el = document.getElementById("content");
      if (!el) return;
      el.scrollTop = atBottom ? el.scrollHeight : scrollTop;
    }
    restoreScroll();
    if (window.requestAnimationFrame) {
      requestAnimationFrame(function () { restoreScroll(); requestAnimationFrame(restoreScroll); });
    }
    if (RT.page === "dashboard") RT.drawSpark("spark-dash", RT.state && RT.state.engine ? RT.state.engine.buckets : []);
    if (RT.page === "engine") RT.drawSpark("spark-engine", RT.state && RT.state.engine ? RT.state.engine.buckets : []);
    if (RT.page === "routes" && !RT.routesData) RT.loadRoutes();
  };

  RT.drawSpark = function (id, data) {
    var c = document.getElementById(id);
    if (!c) return;
    var dpr = window.devicePixelRatio || 1;
    var w = c.clientWidth || 300, h = 46;
    c.width = Math.floor(w * dpr); c.height = Math.floor(h * dpr);
    var ctx = c.getContext("2d");
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    data = data || [];
    var n = Math.max(12, data.length);
    var max = 1;
    for (var i = 0; i < data.length; i++) max = Math.max(max, Number(data[i]) || 0);
    var gap = 2;
    var bw = Math.max(1, (w - gap * (n - 1)) / n);
    var grad = ctx.createLinearGradient(0, 0, 0, h);
    grad.addColorStop(0, "rgba(37,99,235,.95)");
    grad.addColorStop(1, "rgba(6,182,212,.35)");
    ctx.fillStyle = grad;
    for (var k = 0; k < n; k++) {
      var v = k < data.length ? Number(data[k]) || 0 : 0;
      var bh = Math.max(1.5, (v / max) * (h - 6));
      var x = k * (bw + gap);
      var y = h - bh;
      var r = Math.min(2.5, bw / 2);
      ctx.beginPath();
      ctx.moveTo(x + r, y);
      ctx.lineTo(x + bw - r, y);
      ctx.quadraticCurveTo(x + bw, y, x + bw, y + r);
      ctx.lineTo(x + bw, h);
      ctx.lineTo(x, h);
      ctx.lineTo(x, y + r);
      ctx.quadraticCurveTo(x, y, x + r, y);
      ctx.fill();
    }
  };

  /* ---------------- refresh ---------------- */
  RT.refresh = function (opts) {
    opts = opts || {};
    if (RT.refreshing) return Promise.resolve(RT.state);
    RT.refreshing = true;
    return RT.api("/api/state").then(function (data) {
      RT.state = data;
      RT.failCount = 0;
      RT.lastRefresh = Date.now();
      RT.renderShell();
      var focusOnSettings = RT.page === "settings" && RT.dirty;
      var editing = document.activeElement && /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName);
      var userScrolling = RT.lastUserScroll && (Date.now() - RT.lastUserScroll < 1200);
      if (!RT.modal && !focusOnSettings && !userScrolling && !(editing && RT.page === "settings")) RT.renderPage();
      if (RT.page === "logs" && RT.logs.live) RT.loadLogs(true);
      return data;
    }).catch(function (err) {
      RT.failCount++;
      if (RT.failCount === 1) RT.toast(RT.errorText(err), "err");
      var svc = document.getElementById("svc-badge");
      if (svc) { svc.className = "svc-badge err"; svc.querySelector("span:last-child").textContent = RT.errorText(err); }
      throw err;
    }).then(function (v) { RT.refreshing = false; return v; }, function (e) { RT.refreshing = false; throw e; });
  };

  RT.goto = function (page) {
    if (["dashboard", "targets", "excludes", "engine", "routes", "logs", "settings"].indexOf(page) < 0) page = "dashboard";
    if (RT.page === page) return;
    RT.page = page;
    RT.dirty = false;
    try { history.replaceState(null, "", "#" + page); } catch (e) { }
    RT.renderShell();
    RT._renderedPage = null;
    var navContent = document.getElementById("content");
    if (navContent) navContent.scrollTop = 0;
    RT.renderPage();
    if (page === "routes") RT.loadRoutes();
    if (page === "logs") RT.loadLogs(false);
  };

  /* ---------------- shared actions ---------------- */
  function reg(name, fn) { RT.actions[name] = fn; }
  reg("nav", function (el) { RT.goto(el.getAttribute("data-page")); });
  reg("modal-close", function () { RT.closeModal(); });
  reg("refresh", function () { RT.refresh().then(function () { RT.toast(RT.t("toast.refreshed"), "ok"); }).catch(function () { }); });
  reg("wizard", function () { RT.openWizard(); });
  reg("goto", function (el) { RT.goto(el.getAttribute("data-page")); });
  reg("copy", function (el) { RT.copy(el.getAttribute("data-copy") || ""); });
  reg("engine-start", function () {
    RT.run(RT.api("/api/engine/start", { method: "POST", body: {} }), { toast: RT.t("engine.started"), done: function () { RT.refresh(); } });
  });
  reg("engine-stop", function () {
    RT.confirm({ title: RT.t("engine.stop"), message: RT.t("engine.stoppedMsg") + "?", danger: true, confirmText: RT.t("engine.stop") })
      .then(function (ok) { if (ok) RT.run(RT.api("/api/engine/stop", { method: "POST", body: {} }), { toast: RT.t("engine.stoppedMsg"), done: function () { RT.refresh(); } }); });
  });
  reg("engine-restart", function () {
    RT.run(RT.api("/api/engine/restart", { method: "POST", body: {} }), { toast: RT.t("engine.restarted"), done: function () { RT.refresh(); } });
  });
  reg("apply", function () {
    RT.run(RT.api("/api/engine/apply", { method: "POST", body: {} }), { toast: RT.t("toast.applied"), done: function () { setTimeout(function () { RT.refresh(); }, 800); } });
  });
  reg("backup", function () {
    RT.run(RT.api("/api/system/backup", { method: "POST", body: {} })).then(function (data) {
      if (data) RT.toast(RT.t("settings.backupCreated", { path: data.path }), "ok");
      RT.refresh();
    });
  });
  reg("restore-routes", function () {
    RT.confirm({ title: RT.t("routes.restore"), message: RT.t("routes.restoreConfirm"), danger: true, confirmText: RT.t("routes.restore") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/system/restore-routes", { method: "POST", body: {} }), { toast: RT.t("routes.restored"), done: function () { RT.refresh(); } });
      });
  });
  reg("open-logs", function () { RT.goto("logs"); });
  reg("lang", function () { RT.setLanguage(RT.lang === "zh-CN" ? "en-US" : "zh-CN"); });
  reg("export-diagnostics", function () {
    RT.run(RT.api("/api/system/diagnostics", { method: "POST", body: {} })).then(function (data) {
      if (!data) return;
      RT.openModal({
        size: "md",
        title: RT.t("settings.exportDiagnostics"),
        body: '<div class="small muted" style="line-height:1.7;margin-bottom:10px">' + RT.t("settings.exportDiagnosticsHint") + '</div>' +
          '<div class="code-line"><span style="flex:1" class="mono">' + RT.esc(data.path || "") + '</span></div>'
      });
    });
  });
  reg("uninstall", function () {
    RT.openModal({
      size: "sm",
      title: RT.t("settings.uninstallTitle"),
      body: '<div class="muted" style="line-height:1.75">' + RT.t("settings.uninstallConfirm") + '</div>' +
        '<label style="display:flex;align-items:flex-start;gap:9px;margin-top:16px;cursor:pointer">' +
          '<input type="checkbox" id="uninstall-remove-data" style="margin-top:3px">' +
          '<span class="small">' + RT.t("settings.uninstallRemoveData") + '</span>' +
        '</label>',
      footer: '<div class="spacer"></div>' +
        '<button class="btn" data-action="modal-close">' + RT.t("common.cancel") + '</button>' +
        '<button class="btn btn-danger" data-action="uninstall-go">' + RT.t("settings.uninstallBtn") + '</button>',
      onOpen: function (root) {
        var go = root.querySelector('[data-action="uninstall-go"]');
        if (!go) return;
        go.addEventListener("click", function () {
          var box = document.getElementById("uninstall-remove-data");
          var removeData = !!(box && box.checked);
          RT.closeModal();
          RT.run(RT.api("/api/system/uninstall", { method: "POST", body: { removeData: removeData } })).then(function (data) {
            if (!data) return;
            RT.openModal({
              size: "sm",
              title: RT.t("settings.uninstallTitle"),
              body: '<div class="muted" style="line-height:1.75">' + RT.t("settings.uninstallStarted") + '</div>',
              footer: false,
              closeOnOverlay: false
            });
            setTimeout(function () { try { window.close(); } catch (e) { } }, 2500);
          });
        });
      }
    });
  });
  reg("test-selftest", function () {
    RT.run(RT.api("/api/system/self-test", { method: "POST", body: {} })).then(function (data) {
      if (!data) return;
      RT.openModal({
        size: "lg",
        title: RT.t("settings.runSelfTest") + " · " + (data.ok ? RT.t("settings.selfTestOk") : RT.t("settings.selfTestFail")),
        body: '<pre style="white-space:pre-wrap;font-family:var(--mono);font-size:12px;line-height:1.6;margin:0">' + RT.esc(data.report || "") + "</pre>"
      });
    });
  });

  RT.setLanguage = function (lang) {
    RT.lang = lang === "en-US" ? "en-US" : "zh-CN";
    document.documentElement.lang = RT.lang;
    RT.api("/api/config", { method: "POST", body: { language: RT.lang } }).catch(function () { });
    RT.renderShell();
    RT.renderPage(true);
    RT.applyStaticI18n();
  };

  RT.applyStaticI18n = function () {
    var els = document.querySelectorAll("[data-i18n]");
    for (var i = 0; i < els.length; i++) els[i].textContent = RT.t(els[i].getAttribute("data-i18n"));
    var sideVer = document.getElementById("side-version");
    if (sideVer && RT.state) sideVer.textContent = "v" + (RT.state.version || "1.0.0");
  };

  /* ---------------- dashboard ---------------- */
  RT.banner = function (type, icon, html) {
    return '<div class="banner banner-' + type + '"><svg class="icon"><use href="#' + icon + '"/></svg><div>' + html + "</div></div>";
  };

  RT.gatewayCard = function (role) {
    var s = RT.state;
    var gw = s.gateways[role === "main" ? "main" : "secondary"];
    var cls = role === "main" ? "" : " secondary";
    var up = gw.up;
    var badge = '<span class="badge ' + (up ? "ok" : "err") + '"><span class="dot"></span>' + (up ? RT.t("common.online") : RT.t("common.offline")) + "</span>";
    if (!gw.configured) badge = '<span class="badge gray">' + RT.t("common.notConfigured") + "</span>";
    var probeLine = "";
    if (role !== "main" && s.engine && s.config) {
      var pm = s.config.secondaryProbeMode || "auto";
      probeLine = '<div class="range-note" style="padding:0 20px 14px">' +
        RT.t("settings.probeMode") + "：" + RT.t("settings.probeMode." + pm) +
        " · " + RT.esc(s.engine.secondaryHealthDetail || s.engine.secondaryHealth || "—") +
        " · " + RT.t("settings.liveTtl") + " " + RT.esc(s.config.liveRouteTtlSeconds || 3600) + "s</div>";
    }
    return '<div class="card gw-card' + cls + '">' +
      '<div class="gw-head"><div><div class="gw-role">' + (role === "main" ? RT.t("common.main") : RT.t("common.secondary")) + '</div>' +
      '<div class="gw-name"><svg class="icon"><use href="#i-wifi"/></svg>' + RT.esc(gw.adapterName || gw.nicName || RT.t("common.notConfigured")) + "</div></div>" + badge + "</div>" +
      '<div class="gw-meta">' +
        '<div><div class="k">' + RT.t("settings.gatewayIp") + '</div><div class="v mono">' + RT.esc(gw.gateway || "—") + "</div></div>" +
        '<div><div class="k">IPv4</div><div class="v mono">' + RT.esc((gw.ipv4 && gw.ipv4[0]) || "—") + "</div></div>" +
        '<div><div class="k">' + RT.t("dash.metric") + '</div><div class="v">' + RT.esc(gw.metric) + "</div></div>" +
      "</div>" +
      '<div style="padding:0 20px 16px;display:flex;align-items:center;gap:8px;flex-wrap:wrap">' +
        '<span class="badge ' + (gw.defaultRoute ? "info" : "gray") + '">' + (gw.defaultRoute ? RT.t("dash.defaultRoute") : RT.t("dash.noDefaultRoute")) + "</span>" +
        '<span class="badge outline">' + RT.esc(gw.nicName || "—") + "</span>" +
        '<span class="spacer" style="flex:1"></span>' +
        '<button class="btn btn-sm btn-ghost" data-action="goto" data-page="settings">' + RT.t("common.edit") + "</button>" +
      "</div>" + probeLine + "</div>";
  };

  RT.emptyBox = function (icon, title, sub) {
    return '<div class="empty"><svg class="icon"><use href="#' + icon + '"/></svg><div class="empty-title">' + RT.esc(title) + '</div><div class="empty-sub">' + RT.esc(sub) + "</div></div>";
  };

  RT.dashboardPage = function () {
    var s = RT.state;
    if (!s) return '<div class="card card-body"><div class="skeleton" style="width:60%"></div></div>';
    var eng = s.engine, cfg = s.config, counts = s.counts;
    var html = "";
    if (!s.configReady) {
      html += RT.banner("warn", "i-alert", "<strong>" + RT.t("dash.configMissing") + "</strong><br>" + RT.t("dash.configMissingSub") +
        '<div style="margin-top:10px"><button class="btn btn-sm btn-primary" data-action="wizard">' + RT.t("wizard.open") + "</button></div>");
    } else if (!eng.running) {
      html += RT.banner("info", "i-info", "<strong>" + RT.t("dash.engineDisabled") + "</strong><br>" + RT.t("dash.engineDisabledSub") +
        '<div style="margin-top:10px;display:flex;gap:8px"><button class="btn btn-sm btn-primary" data-action="engine-start">' + RT.t("dash.engineOn") + "</button>" +
        '<button class="btn btn-sm" data-action="goto" data-page="engine">' + RT.t("engine.title") + "</button></div>");
    }
    if (eng.running && eng.secondaryFailover) {
      html += RT.banner("warn", "i-alert", "<strong>" + RT.t("dash.failoverTitle") + "</strong><br>" + RT.t("dash.failoverSub"));
    }
    var nextApply = "—";
    if (eng.lastApplyAt && cfg.updateInterval) {
      var d = RT.parseTime(eng.lastApplyAt);
      if (d) nextApply = RT.fmtLocal(new Date(d.getTime() + cfg.updateInterval * 60000));
    }
    html += '<section class="hero">' +
      '<div class="hero-main"><div class="hero-kicker"><span class="dot' + (eng.running ? "" : " off") + '"></span>' + RT.t("dash.engineKicker") + " · " + RT.modeLabel(eng.mode) + "</div>" +
      '<div class="hero-title">' + (eng.running ? RT.t("dash.engineRunning") : RT.t("dash.engineStopped")) + "</div>" +
      '<p class="hero-sub">' + RT.t("dash.lastApply") + "：" + RT.fmtTime(eng.lastApplyAt) + " · " + RT.esc(eng.lastApplyResult || RT.t("dash.lastApplyNever")) +
      "<br>" + RT.t("dash.nextApply") + "：" + RT.fmtTime(nextApply) + " · " + RT.t("dash.uptime") + " " + RT.fmtDur(eng.uptimeSeconds) + "</p>" +
      '<div class="hero-actions">' +
        (eng.running ? '<button class="btn" data-action="engine-stop"><svg class="icon"><use href="#i-stop"/></svg>' + RT.t("dash.engineOff") + "</button>"
                     : '<button class="btn btn-primary" data-action="engine-start"><svg class="icon"><use href="#i-play"/></svg>' + RT.t("dash.engineOn") + "</button>") +
        '<button class="btn" data-action="apply"><svg class="icon"><use href="#i-zap"/></svg>' + RT.t("common.applyNow") + "</button>" +
        '<button class="btn" data-action="wizard"><svg class="icon"><use href="#i-settings"/></svg>' + RT.t("dash.wizard") + "</button>" +
      "</div></div>" +
      '<div class="hero-stats">' +
        '<div class="hero-stat"><div class="num">' + RT.fmtNum(counts.targets) + '</div><div class="lbl">' + RT.t("dash.totalTargets") + " · " + RT.t("dash.enabledCount", { n: counts.enabledTargets }) + "</div></div>" +
        '<div class="hero-stat"><div class="num">' + RT.fmtNum(counts.routes) + '</div><div class="lbl">' + RT.t("dash.totalRoutes") + " · " + RT.t("dash.ofMax", { n: cfg.engineMaxRoutes }) + "</div></div>" +
        '<div class="hero-stat"><div class="num">' + RT.fmtNum(counts.excludes) + '</div><div class="lbl">' + RT.t("dash.totalExcludes") + " · " + RT.t("dash.enabledCount", { n: counts.enabledExcludes }) + "</div></div>" +
        '<div class="hero-stat"><div class="num">' + RT.fmtNum(eng.events) + '</div><div class="lbl">' + RT.t("dash.totalEvents") + " · " + RT.t("engine.errors") + " " + RT.fmtNum(eng.errors) + "</div></div>" +
      "</div></section>";

    // Auto-follow rewrites the saved gateway. Show it as a dismissible-by-refresh
    // notice so the changed IP is not only visible in the log.
    if (eng.gatewayNotice) {
      html += RT.banner("info", "i-refresh",
        "<strong>" + RT.t("dash.gatewayFollowed") + "</strong> " + RT.esc(eng.gatewayNotice) +
        (eng.gatewayNoticeAt ? ' <span class="muted small">' + RT.esc(eng.gatewayNoticeAt) + "</span>" : ""));
    }

    html += '<div class="grid grid-2">' + RT.gatewayCard("main") + RT.gatewayCard("secondary") + "</div>";

    var recent = eng.recent || [];
    var rows = recent.slice(0, 8).map(function (r) {
      var kind = RT.t("engine.kind." + (r.kind || "none"));
      var action = RT.t("engine.action." + (r.action || "no-match"));
      var kc = r.kind === "exclude" ? "warn" : (r.kind === "process" ? "violet" : (r.kind === "none" ? "gray" : "info"));
      return "<tr><td class=\"nowrap mono\">" + RT.esc(r.time) + '</td><td><div class="cell-main">' + RT.esc(r.process || "—") + '</div><div class="cell-sub">PID ' + RT.esc(r.pid) + "</div></td>" +
        '<td><div class="cell-main">' + RT.esc(r.query || "—") + '</div><div class="cell-sub mono">' + RT.esc(r.ips || "") + '</div></td>' +
        '<td><span class="badge ' + kc + '">' + RT.esc(kind) + '</span></td><td class="small muted">' + RT.esc(action) + "</td></tr>";
    }).join("");
    html += '<div class="grid" style="grid-template-columns:minmax(0,1.55fr) minmax(0,1fr)">' +
      '<div class="card"><div class="card-head"><div><div class="card-title"><svg class="icon"><use href="#i-zap"/></svg>' + RT.t("dash.recent") + '</div><div class="card-sub">' + RT.t("dash.recentSub") + "</div></div>" +
      '<button class="btn btn-sm btn-ghost" data-action="goto" data-page="engine">' + RT.t("common.details") + '<svg class="icon"><use href="#i-chevron"/></svg></button></div>' +
      '<div class="card-body tight">' + (rows ? '<div style="overflow:auto"><table class="table"><thead><tr><th>' + RT.t("engine.col.time") + "</th><th>" + RT.t("engine.col.process") + "</th><th>" + RT.t("engine.col.query") + "</th><th>" + RT.t("engine.col.kind") + "</th><th>" + RT.t("engine.col.action") + "</th></tr></thead><tbody>" + rows + "</tbody></table></div>" : RT.emptyBox("i-zap", RT.t("dash.noRecent"), "")) + "</div></div>" +
      '<div class="stack">' +
        '<div class="card"><div class="card-head"><div><div class="card-title"><svg class="icon"><use href="#i-server"/></svg>' + RT.t("dash.service") + '</div><div class="card-sub">' + RT.t("dash.quickTip") + "</div></div></div>" +
        '<div class="card-body">' +
          '<div class="info-list">' +
            infoRow(RT.t("settings.serviceState"), '<span class="badge ' + (s.system.service.state === "running" ? "ok" : (s.system.service.state === "standalone" ? "warn" : "err")) + '">' + RT.t("service.state." + s.system.service.state) + "</span>") +
            infoRow(RT.t("dash.autoStart"), s.system.service.autoStart ? '<span class="badge ok">' + RT.t("dash.autoStartOn") + "</span>" : '<span class="badge gray">' + RT.t("dash.autoStartOff") + "</span>") +
            infoRow(RT.t("common.port"), '<span class="mono">' + RT.esc(s.system.port) + "</span>") +
            infoRow(RT.t("dash.uptime"), RT.fmtDur(s.system.uptimeSeconds)) +
          "</div>" +
          '<div class="divider"></div>' +
          '<div class="btn-row">' +
            '<button class="btn btn-sm" data-action="backup"><svg class="icon"><use href="#i-download"/></svg>' + RT.t("dash.backup") + "</button>" +
            '<button class="btn btn-sm" data-action="restore-routes"><svg class="icon"><use href="#i-refresh"/></svg>' + RT.t("dash.restore") + "</button>" +
          "</div>" +
          '<div class="small muted" style="margin-top:14px;margin-bottom:6px">' + RT.t("dash.dataDir") + '</div>' +
          '<div class="code-line"><span style="flex:1">' + RT.esc(s.system.dataDir) + '</span><button class="icon-btn" data-action="copy" data-copy="' + RT.attr(s.system.dataDir) + '" title="' + RT.attr(RT.t("common.copy")) + '"><svg class="icon"><use href="#i-copy"/></svg></button></div>' +
        "</div></div>" +
        '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-globe"/></svg>' + RT.t("dash.hosts") + "</div>" +
        '<button class="btn btn-sm btn-ghost" data-action="goto" data-page="excludes">' + RT.t("common.details") + "</button></div>" +
        '<div class="card-body"><div class="counters" style="grid-template-columns:repeat(2,1fr)">' +
          '<div class="counter"><div class="n">' + RT.fmtNum(s.hosts.entryCount) + '</div><div class="l">' + RT.t("dash.hostsEntries") + "</div></div>" +
          '<div class="counter"><div class="n" style="font-size:13px">' + (s.hosts.blockPresent ? RT.t("status.Applied") : RT.t("common.pending")) + '</div><div class="l">' + RT.t("common.status") + "</div></div>" +
        "</div><div class=\"small muted\" style=\"margin-top:12px\">" + (s.hosts.lastUpdated ? RT.t("common.updated") + " " + RT.esc(s.hosts.lastUpdated) : RT.t("excludes.hostsMissing")) + "</div></div></div>" +
      "</div></div>";
    return html;
  };

  function infoRow(k, v) {
    return '<div class="info-row"><span class="k">' + RT.esc(k) + '</span><span class="v">' + v + "</span></div>";
  }
  RT.infoRow = infoRow;

  /* ---------------- settings ---------------- */
  function adapterOptions(selected, allowLoopback) {
    var adapters = (RT.state && RT.state.adapters) || [];
    var list = adapters.filter(function (a) {
      if (!allowLoopback && /Loopback/i.test(a.name)) return false;
      return a.isUp;
    });
    var html = "";
    var found = false;
    list.forEach(function (a) {
      var label = a.name + " · " + (a.ipv4[0] || "no-ip") + (a.gateways.length ? " · " + a.gateways[0] : "");
      if (a.name === selected) found = true;
      html += '<option value="' + RT.attr(a.name) + '"' + (a.name === selected ? " selected" : "") + ">" + RT.esc(label) + "</option>";
    });
    if (selected && !found) html = '<option value="' + RT.attr(selected) + '" selected>' + RT.esc(selected) + "</option>" + html;
    return html;
  }

  function findAdapter(name) {
    var adapters = (RT.state && RT.state.adapters) || [];
    for (var i = 0; i < adapters.length; i++) if (adapters[i].name === name) return adapters[i];
    return null;
  }

  function gatewayOptions(adapter, selected) {
    var html = "";
    var seen = {};
    if (adapter && adapter.gateways) {
      adapter.gateways.forEach(function (g) {
        seen[g] = true;
        html += '<option value="' + RT.attr(g) + '"' + (g === selected ? " selected" : "") + ">" + RT.esc(g) + "</option>";
      });
    }
    if (selected && !seen[selected]) html += '<option value="' + RT.attr(selected) + '" selected>' + RT.esc(selected) + "</option>";
    html += '<option value="__custom__">' + RT.t("wizard.manual") + "</option>";
    return html;
  }

  RT.settingsPage = function () {
    var s = RT.state;
    if (!s) return "";
    var cfg = s.config;
    var mainA = findAdapter(cfg.mainNicName) || null;
    var secA = findAdapter(cfg.secondaryNicName) || null;
    var html = "";
    if (!s.configReady) {
      html += RT.banner("warn", "i-alert", "<strong>" + RT.t("settings.configInvalid", { errors: (s.configErrors || []).map(function (e) { return RT.t("config." + e); }).join("，") }) + "</strong>");
    }
    html += '<div class="grid grid-2">' +
      '<div class="card"><div class="card-head"><div><div class="card-title"><svg class="icon"><use href="#i-wifi"/></svg>' + RT.t("settings.gateway") + '</div><div class="card-sub">' + RT.t("settings.gatewayHint") + "</div></div></div>" +
      '<div class="card-body"><form data-form="config" class="form-section">' +
        '<div class="form-grid">' +
          '<div class="field"><label>' + RT.t("wizard.mainNic") + '</label><select class="select" id="cfg-main-nic" name="mainNicName">' + adapterOptions(cfg.mainNicName) + "</select></div>" +
          '<div class="field"><label>' + RT.t("wizard.mainGw") + '</label><select class="select" id="cfg-main-gw" name="mainGateway">' + gatewayOptions(mainA, cfg.mainGateway) + "</select>" +
            '<input class="input mono' + (mainA && mainA.gateways.indexOf(cfg.mainGateway) >= 0 ? " hidden" : "") + '" id="cfg-main-gw-custom" placeholder="10.0.0.1" value="' + RT.attr(mainA && mainA.gateways.indexOf(cfg.mainGateway) >= 0 ? "" : cfg.mainGateway) + '"></div>' +
          '<div class="field"><label>' + RT.t("wizard.secNic") + '</label><select class="select" id="cfg-sec-nic" name="secondaryNicName">' + adapterOptions(cfg.secondaryNicName) + "</select></div>" +
          '<div class="field"><label>' + RT.t("wizard.secGw") + '</label><select class="select" id="cfg-sec-gw" name="secondaryGateway">' + gatewayOptions(secA, cfg.secondaryGateway) + "</select>" +
            '<input class="input mono' + (secA && secA.gateways.indexOf(cfg.secondaryGateway) >= 0 ? " hidden" : "") + '" id="cfg-sec-gw-custom" placeholder="192.168.1.1" value="' + RT.attr(secA && secA.gateways.indexOf(cfg.secondaryGateway) >= 0 ? "" : cfg.secondaryGateway) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.metric") + '（主）</label><input class="input" type="number" min="1" max="9999" id="cfg-main-metric" value="' + RT.attr(cfg.mainGatewayMetric) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.metric") + '（次）</label><input class="input" type="number" min="1" max="9999" id="cfg-sec-metric" value="' + RT.attr(cfg.secondaryGatewayMetric) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.customDns") + '</label><input class="input mono" id="cfg-dns" value="' + RT.attr(cfg.customDns) + '" placeholder="223.5.5.5"></div>' +
          '<div class="field"><label>' + RT.t("settings.interval") + '</label><input class="input" type="number" min="1" max="1440" id="cfg-interval" value="' + RT.attr(cfg.updateInterval) + '"></div>' +
        "</div>" +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.manageMetric") + '</div><div class="d">' + RT.t("settings.manageMetricDesc") + '</div></div><button type="button" class="switch' + (cfg.manageInterfaceMetric ? " on" : "") + '" data-toggle="manageInterfaceMetric"></button></div>' +
        '<div class="row"><button class="btn btn-primary" type="submit">' + RT.t("settings.save") + "</button>" +
        '<button class="btn" type="button" data-action="wizard">' + RT.t("wizard.open") + "</button></div>" +
      "</form></div></div>" +

      '<div class="card"><div class="card-head"><div><div class="card-title"><svg class="icon"><use href="#i-engine"/></svg>' + RT.t("settings.engine") + '</div><div class="card-sub">' + RT.t("engine.sub") + "</div></div></div>" +
      '<div class="card-body"><form data-form="engine" class="form-section">' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.engineEnabled") + '</div><div class="d">' + RT.t("settings.engineEnabledDesc") + '</div></div><button type="button" class="switch' + (cfg.engineEnabled ? " on" : "") + '" data-toggle="engineEnabled"></button></div>' +
        '<div class="form-grid">' +
          '<div class="field"><label>' + RT.t("settings.ttl") + '</label><input class="input" type="number" min="60" max="86400" id="eng-ttl" value="' + RT.attr(cfg.engineTtlSeconds) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.maxRoutes") + '</label><input class="input" type="number" min="20" max="5000" id="eng-max" value="' + RT.attr(cfg.engineMaxRoutes) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.checkInterval") + '</label><input class="input" type="number" min="10" max="3600" id="eng-check" value="' + RT.attr(cfg.routeCheckInterval) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.probeInterval") + '</label><input class="input" type="number" min="3" max="120" id="eng-probe" value="' + RT.attr(cfg.secondaryProbeSeconds) + '"><div class="range-note">' + RT.t("settings.probeIntervalHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.probeThreshold") + '</label><input class="input" type="number" min="1" max="10" id="eng-probe-threshold" value="' + RT.attr(cfg.secondaryFailThreshold) + '"><div class="range-note">' + RT.t("settings.probeThresholdHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.probeRecover") + '</label><input class="input" type="number" min="1" max="10" id="eng-probe-recover" value="' + RT.attr(cfg.secondaryRecoverThreshold) + '"><div class="range-note">' + RT.t("settings.probeRecoverHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.probeDomain") + '</label><input class="input mono" id="eng-probe-domain" value="' + RT.attr(cfg.secondaryProbeDomain) + '" placeholder="www.baidu.com"><div class="range-note">' + RT.t("settings.probeDomainHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.probeMode") + '</label><select class="select" id="eng-probe-mode">' +
            ["auto", "ping", "dns", "tcp"].map(function (m) { return '<option value="' + m + '"' + ((cfg.secondaryProbeMode || "auto") === m ? " selected" : "") + '>' + RT.t("settings.probeMode." + m) + '</option>'; }).join("") +
            '</select><div class="range-note">' + RT.t("settings.probeModeHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.probePort") + '</label><input class="input" type="number" min="1" max="65535" id="eng-probe-port" value="' + RT.attr(cfg.secondaryProbeTcpPort) + '"><div class="range-note">' + RT.t("settings.probePortHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.liveTtl") + '</label><input class="input" type="number" min="60" max="86400" id="eng-live-ttl" value="' + RT.attr(cfg.liveRouteTtlSeconds) + '"><div class="range-note">' + RT.t("settings.liveTtlHint") + '</div></div>' +
          '<div class="field"><label>' + RT.t("settings.maxIps") + '</label><input class="input" type="number" min="1" max="64" id="eng-maxips" value="' + RT.attr(cfg.maxIpsPerDomain) + '"></div>' +
          '<div class="field"><label>' + RT.t("settings.retention") + '</label><input class="input" type="number" min="1" max="3650" id="eng-retention" value="' + RT.attr(cfg.logRetentionDays) + '"><div class="range-note">' + RT.t("settings.retentionHint") + '</div></div>' +
        "</div>" +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.processReconnect") + '</div><div class="d">' + RT.t("settings.processReconnectDesc") + '</div></div><button type="button" class="switch' + (cfg.processReconnect ? " on" : "") + '" data-toggle="processReconnect"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.failover") + '</div><div class="d">' + RT.t("settings.failoverDesc") + '</div></div><button type="button" class="switch' + (cfg.failoverToMain ? " on" : "") + '" data-toggle="failoverToMain"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.autoFollow") + '</div><div class="d">' + RT.t("settings.autoFollowDesc") + '</div></div><button type="button" class="switch' + (cfg.autoFollowGateway ? " on" : "") + '" data-toggle="autoFollowGateway"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.hostsSync") + '</div><div class="d">' + RT.t("settings.hostsSyncDesc") + '</div></div><button type="button" class="switch' + (cfg.enableHostsSync ? " on" : "") + '" data-toggle="enableHostsSync"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("settings.detailed") + '</div><div class="d">' + RT.t("settings.detailedDesc") + '</div></div><button type="button" class="switch' + (cfg.enableDetailedLogging ? " on" : "") + '" data-toggle="enableDetailedLogging"></button></div>' +
        '<div class="row"><button class="btn btn-primary" type="submit">' + RT.t("common.save") + "</button>" +
        '<button class="btn" type="button" data-action="engine-restart">' + RT.t("engine.restart") + "</button></div>" +
      "</form></div></div></div>";

    var backups = s.backups || [];
    var backupRows = backups.map(function (b) {
      return '<div class="info-row"><span class="k mono">' + RT.esc(b.name) + '</span><span class="v"><span class="muted small" style="font-weight:400">' + RT.esc(b.time) + " · " + RT.fmtNum(b.size) + ' B</span> <button class="btn btn-sm" data-action="restore-backup" data-name="' + RT.attr(b.name) + '">' + RT.t("settings.restoreBackup") + "</button></span></div>";
    }).join("") || '<div class="muted small">' + RT.t("settings.noBackups") + "</div>";

    html += '<div class="grid grid-2">' +
      '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-database"/></svg>' + RT.t("settings.data") + "</div>" +
      '<div class="card-tools"><button class="btn btn-sm btn-primary" data-action="backup">' + RT.t("settings.backupNow") + "</button></div></div>" +
      '<div class="card-body">' + backupRows +
      '<div class="divider"></div>' +
      '<div class="btn-row" style="margin-top:12px">' +
        '<button class="btn btn-sm btn-danger" data-action="factory-reset">' + RT.t("settings.factoryBtn") + "</button>" +
      "</div>" +
      "</div></div>" +

      '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-server"/></svg>' + RT.t("settings.service") + "</div>" +
      '<span class="badge ' + (s.system.service.state === "running" ? "ok" : (s.system.service.state === "standalone" ? "warn" : "err")) + '">' + RT.t("service.state." + s.system.service.state) + "</span></div>" +
      '<div class="card-body"><div class="info-list">' +
        infoRow(RT.t("settings.autoStart"), s.system.service.autoStart ? RT.t("common.yes") : RT.t("common.no")) +
        infoRow(RT.t("settings.installDir"), '<span class="mono">' + RT.esc(s.system.installDir) + "</span>") +
        infoRow(RT.t("settings.port"), '<span class="mono">' + RT.esc(s.system.port) + "</span>") +
        infoRow(RT.t("common.version"), '<span class="mono">V' + RT.esc(s.version) + "</span>") +
        infoRow(RT.t("settings.language"), RT.lang === "zh-CN" ? "简体中文" : "English") +
      "</div>" +
      '<div class="small muted" style="margin-top:14px;line-height:1.6">' + RT.t("settings.uninstallHint") + "</div>" +
      '<div class="btn-row" style="margin-top:14px">' +
        '<button class="btn btn-sm" data-action="lang">' + (RT.lang === "zh-CN" ? "English" : "简体中文") + "</button>" +
        '<button class="btn btn-sm" data-action="test-selftest">' + RT.t("settings.runSelfTest") + "</button>" +
        '<button class="btn btn-sm" data-action="export-diagnostics">' + RT.t("settings.diagnostics") + "</button>" +
        '<button class="btn btn-sm btn-danger" data-action="uninstall">' + RT.t("settings.uninstallBtn") + "</button>" +
      "</div>" +
      '<div class="divider"></div><div class="small muted" style="line-height:1.6">' + RT.t("settings.aboutText") + "</div>" +
      "</div></div></div>";
    return html;
  };

  RT.collectConfig = function (form) {
    var cfg = {};
    function val(id) { var e = document.getElementById(id); return e ? e.value.trim() : ""; }
    function num(id, def) { var v = parseInt(val(id), 10); return isNaN(v) ? def : v; }
    function sw(name) { var b = document.querySelector('[data-toggle="' + name + '"]'); return b ? b.classList.contains("on") : false; }
    if (form === "config") {
      cfg.mainNicName = val("cfg-main-nic");
      var mg = val("cfg-main-gw"); if (mg === "__custom__" || !mg) mg = val("cfg-main-gw-custom"); cfg.mainGateway = mg;
      cfg.secondaryNicName = val("cfg-sec-nic");
      var sg = val("cfg-sec-gw"); if (sg === "__custom__" || !sg) sg = val("cfg-sec-gw-custom"); cfg.secondaryGateway = sg;
      cfg.mainGatewayMetric = num("cfg-main-metric", 1);
      cfg.secondaryGatewayMetric = num("cfg-sec-metric", 30);
      cfg.customDns = val("cfg-dns");
      cfg.updateInterval = num("cfg-interval", 60);
      cfg.manageInterfaceMetric = sw("manageInterfaceMetric");
    } else {
      cfg.engineEnabled = sw("engineEnabled");
      cfg.engineTtlSeconds = num("eng-ttl", 1800);
      cfg.engineMaxRoutes = num("eng-max", 300);
      cfg.routeCheckInterval = num("eng-check", 30);
      cfg.secondaryProbeSeconds = num("eng-probe", 8);
      cfg.secondaryFailThreshold = num("eng-probe-threshold", 2);
      cfg.secondaryRecoverThreshold = num("eng-probe-recover", 2);
      cfg.secondaryProbeDomain = val("eng-probe-domain") || "www.baidu.com";
      cfg.secondaryProbeMode = val("eng-probe-mode") || "auto";
      cfg.secondaryProbeTcpPort = num("eng-probe-port", 53);
      cfg.liveRouteTtlSeconds = num("eng-live-ttl", 3600);
      cfg.maxIpsPerDomain = num("eng-maxips", 32);
      cfg.logRetentionDays = num("eng-retention", 7);
      cfg.processReconnect = sw("processReconnect");
      cfg.failoverToMain = sw("failoverToMain");
      cfg.autoFollowGateway = sw("autoFollowGateway");
      cfg.enableHostsSync = sw("enableHostsSync");
      cfg.enableDetailedLogging = sw("enableDetailedLogging");
    }
    return cfg;
  };

  RT.forms.config = function (form) {
    var body = RT.collectConfig("config");
    RT.run(RT.api("/api/config", { method: "POST", body: body }), {
      done: function () {
        RT.dirty = false;
        RT.toast(RT.t("settings.saved"), "ok");
        RT.refresh();
      },
      toast: null
    });
  };
  RT.forms.engine = function () {
    var body = RT.collectConfig("engine");
    RT.run(RT.api("/api/config", { method: "POST", body: body }), {
      done: function () {
        RT.dirty = false;
        RT.toast(RT.t("settings.engineSaved"), "ok");
        RT.refresh();
      }
    });
  };

  /* ---------------- wizard ---------------- */
  RT.openWizard = function () {
    var s = RT.state;
    if (!s) return;
    var adapters = (s.adapters || []).filter(function (a) { return a.isUp && !/Loopback/i.test(a.name); });
    var withGw = adapters.filter(function (a) { return a.gateways && a.gateways.length > 0; });
    var pool = withGw.length >= 2 ? withGw : adapters;
    var wiz = {
      step: 1,
      mainNic: s.config.mainNicName || (pool[0] ? pool[0].name : ""),
      secNic: s.config.secondaryNicName || (pool[1] ? pool[1].name : (pool[0] ? pool[0].name : "")),
      mainGw: s.config.mainGateway || (pool[0] && pool[0].gateways[0] || ""),
      secGw: s.config.secondaryGateway || (pool[1] && pool[1].gateways[0] || ""),
      mainMetric: s.config.mainGatewayMetric || 1,
      secMetric: s.config.secondaryGatewayMetric || 30,
      dns: s.config.customDns || "223.5.5.5",
      interval: s.config.updateInterval || 60,
      engineOn: true,
      hostsSync: s.config.enableHostsSync,
      manageMetric: s.config.manageInterfaceMetric
    };
    if (wiz.secNic === wiz.mainNic && pool.length > 1) wiz.secNic = pool[1].name;

    function adapter(name) {
      for (var i = 0; i < adapters.length; i++) if (adapters[i].name === name) return adapters[i];
      return null;
    }
    function nicOptions(selected) {
      return pool.map(function (a) {
        return '<option value="' + RT.attr(a.name) + '"' + (a.name === selected ? " selected" : "") + ">" + RT.esc(a.name + " · " + (a.ipv4[0] || "—") + (a.gateways[0] ? " · " + a.gateways[0] : "")) + "</option>";
      }).join("");
    }
    function gwOptions(name, selected) {
      var a = adapter(name);
      var opts = "";
      var seen = {};
      if (a) a.gateways.forEach(function (g) { seen[g] = true; opts += '<option value="' + RT.attr(g) + '"' + (g === selected ? " selected" : "") + ">" + RT.esc(g) + "</option>"; });
      if (selected && !seen[selected]) opts += '<option value="' + RT.attr(selected) + '" selected>' + RT.esc(selected) + "</option>";
      opts += '<option value="__custom__">' + RT.t("wizard.manual") + "</option>";
      return opts;
    }
    function step1() {
      if (!pool.length) {
        return '<div class="banner banner-warn" style="margin-bottom:16px"><svg class="icon"><use href="#i-alert"/></svg><div>' + RT.t("wizard.noneDetected") + "</div></div>" +
          '<div class="form-grid"><div class="field"><label>' + RT.t("wizard.mainGw") + '</label><input class="input mono" id="wz-main-gw" value="' + RT.attr(wiz.mainGw) + '" placeholder="10.0.0.1"></div>' +
          '<div class="field"><label>' + RT.t("wizard.secGw") + '</label><input class="input mono" id="wz-sec-gw" value="' + RT.attr(wiz.secGw) + '" placeholder="192.168.1.1"></div>' +
          '<div class="field"><label>' + RT.t("wizard.mainNic") + '</label><input class="input" id="wz-main-nic" value="' + RT.attr(wiz.mainNic) + '" placeholder="WLAN"></div>' +
          '<div class="field"><label>' + RT.t("wizard.secNic") + '</label><input class="input" id="wz-sec-nic" value="' + RT.attr(wiz.secNic) + '" placeholder="以太网"></div></div>';
      }
      return '<div class="wizard-note" style="margin-bottom:16px">' + RT.t("wizard.detected", { n: pool.length }) + " · " + RT.t("wizard.nicHint") + "</div>" +
        '<div class="wizard-gw">' +
          '<div class="gw-select-card"><h4>' + RT.t("wizard.mainNic") + '</h4><div class="field"><select class="select" id="wz-main-nic">' + nicOptions(wiz.mainNic) + "</select></div>" +
          '<div class="field" style="margin-top:10px"><label>' + RT.t("wizard.mainGw") + '</label><select class="select" id="wz-main-gw">' + gwOptions(wiz.mainNic, wiz.mainGw) + "</select>" +
          '<input class="input mono hidden" id="wz-main-gw-custom" style="margin-top:6px" placeholder="10.0.0.1" value="' + RT.attr(wiz.mainGw) + '"></div></div>' +
          '<div class="gw-select-card"><h4>' + RT.t("wizard.secNic") + '</h4><div class="field"><select class="select" id="wz-sec-nic">' + nicOptions(wiz.secNic) + "</select></div>" +
          '<div class="field" style="margin-top:10px"><label>' + RT.t("wizard.secGw") + '</label><select class="select" id="wz-sec-gw">' + gwOptions(wiz.secNic, wiz.secGw) + "</select>" +
          '<input class="input mono hidden" id="wz-sec-gw-custom" style="margin-top:6px" placeholder="192.168.1.1" value="' + RT.attr(wiz.secGw) + '"></div></div>' +
        "</div>";
    }
    function step2() {
      return '<div class="form-grid">' +
        '<div class="field"><label>' + RT.t("wizard.metricMain") + '</label><input class="input" type="number" min="1" max="9999" id="wz-main-metric" value="' + RT.attr(wiz.mainMetric) + '"></div>' +
        '<div class="field"><label>' + RT.t("wizard.metricSec") + '</label><input class="input" type="number" min="1" max="9999" id="wz-sec-metric" value="' + RT.attr(wiz.secMetric) + '"></div>' +
        '<div class="field"><label>' + RT.t("wizard.dns") + '</label><input class="input mono" id="wz-dns" value="' + RT.attr(wiz.dns) + '"></div>' +
        '<div class="field"><label>' + RT.t("wizard.interval") + '</label><input class="input" type="number" min="1" max="1440" id="wz-interval" value="' + RT.attr(wiz.interval) + '"></div>' +
      "</div>" +
      '<div style="margin-top:18px">' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("wizard.engineOn") + '</div><div class="d">' + RT.t("wizard.afterSave") + '</div></div><button type="button" class="switch' + (wiz.engineOn ? " on" : "") + '" data-wiz-toggle="engineOn"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("wizard.hostsOn") + '</div><div class="d">' + RT.t("settings.hostsSyncDesc") + '</div></div><button type="button" class="switch' + (wiz.hostsSync ? " on" : "") + '" data-wiz-toggle="hostsSync"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("wizard.manageMetric") + '</div><div class="d">' + RT.t("settings.manageMetricDesc") + '</div></div><button type="button" class="switch' + (wiz.manageMetric ? " on" : "") + '" data-wiz-toggle="manageMetric"></button></div>' +
      "</div>";
    }
    function step3() {
      return '<div class="summary-list">' +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.mainNic") + '</span><span class="v">' + RT.esc(wiz.mainNic || "—") + "</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.mainGw") + '</span><span class="v">' + RT.esc(wiz.mainGw || "—") + "</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.secNic") + '</span><span class="v">' + RT.esc(wiz.secNic || "—") + "</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.secGw") + '</span><span class="v">' + RT.esc(wiz.secGw || "—") + "</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.metricMain") + " / " + RT.t("wizard.metricSec") + '</span><span class="v">' + RT.esc(wiz.mainMetric) + " / " + RT.esc(wiz.secMetric) + "</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.dns") + '</span><span class="v">' + RT.esc(wiz.dns || "—") + "</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.interval") + '</span><span class="v">' + RT.esc(wiz.interval) + " min</span></div>" +
        '<div class="summary-row"><span class="k">' + RT.t("wizard.engineOn") + '</span><span class="v">' + (wiz.engineOn ? RT.t("common.yes") : RT.t("common.no")) + "</span></div>" +
      "</div>";
    }
    function readStep() {
      function v(id) { var e = document.getElementById(id); return e ? e.value.trim() : null; }
      if (wiz.step === 1) {
        var mn = v("wz-main-nic"), sn = v("wz-sec-nic");
        if (mn != null) wiz.mainNic = mn;
        if (sn != null) wiz.secNic = sn;
        var mg = v("wz-main-gw"), sg = v("wz-sec-gw");
        if (mg === "__custom__") wiz.mainGw = v("wz-main-gw-custom") || "";
        else if (mg != null) wiz.mainGw = mg;
        if (sg === "__custom__") wiz.secGw = v("wz-sec-gw-custom") || "";
        else if (sg != null) wiz.secGw = sg;
        if (!wiz.mainGw && pool.length) { var a = adapter(wiz.mainNic); if (a && a.gateways[0]) wiz.mainGw = a.gateways[0]; }
        if (!wiz.secGw && pool.length) { var b = adapter(wiz.secNic); if (b && b.gateways[0]) wiz.secGw = b.gateways[0]; }
      } else if (wiz.step === 2) {
        wiz.mainMetric = parseInt(v("wz-main-metric"), 10) || 1;
        wiz.secMetric = parseInt(v("wz-sec-metric"), 10) || 30;
        wiz.dns = v("wz-dns") || "";
        wiz.interval = parseInt(v("wz-interval"), 10) || 60;
      }
    }
    function render() {
      var body = wiz.step === 1 ? step1() : (wiz.step === 2 ? step2() : step3());
      var footer = '<div class="spacer"></div>' +
        (wiz.step > 1 ? '<button class="btn" data-wz="back">' + RT.t("common.back") + "</button>" : "") +
        '<button class="btn" data-action="modal-close">' + RT.t("common.cancel") + "</button>" +
        (wiz.step < 3 ? '<button class="btn btn-primary" data-wz="next">' + RT.t("common.next") + '<svg class="icon"><use href="#i-chevron"/></svg></button>'
                      : '<button class="btn btn-primary" data-wz="save">' + RT.t("common.finish") + "</button>");
      var steps = '<div class="steps">' +
        '<div class="step ' + (wiz.step === 1 ? "active" : "done") + '"><span class="n">1</span>' + RT.t("wizard.step1") + "</div><div class=\"step-line\"></div>" +
        '<div class="step ' + (wiz.step === 2 ? "active" : (wiz.step > 2 ? "done" : "")) + '"><span class="n">2</span>' + RT.t("wizard.step2") + "</div><div class=\"step-line\"></div>" +
        '<div class="step ' + (wiz.step === 3 ? "active" : "") + '"><span class="n">3</span>' + RT.t("wizard.step3") + "</div></div>";
      RT.openModal({
        size: "lg",
        title: RT.t("wizard.title"),
        sub: RT.t("wizard.sub"),
        body: steps + '<div id="wz-body">' + body + "</div>",
        footer: footer,
        onOpen: function (root) {
          function bindToggles() {
            root.querySelectorAll("[data-wiz-toggle]").forEach(function (b) {
              b.addEventListener("click", function () {
                var k = b.getAttribute("data-wiz-toggle");
                wiz[k] = !wiz[k];
                b.classList.toggle("on", wiz[k]);
              });
            });
          }
          bindToggles();
          var mainNic = root.querySelector("#wz-main-nic");
          var secNic = root.querySelector("#wz-sec-nic");
          var mgSel = root.querySelector("#wz-main-gw");
          var sgSel = root.querySelector("#wz-sec-gw");
          if (mgSel) mgSel.addEventListener("change", function () {
            var box = root.querySelector("#wz-main-gw-custom");
            if (box) { box.classList.toggle("hidden", mgSel.value !== "__custom__"); if (mgSel.value === "__custom__") box.focus(); }
          });
          if (sgSel) sgSel.addEventListener("change", function () {
            var box = root.querySelector("#wz-sec-gw-custom");
            if (box) { box.classList.toggle("hidden", sgSel.value !== "__custom__"); if (sgSel.value === "__custom__") box.focus(); }
          });
          if (mainNic) mainNic.addEventListener("change", function () {
            readStep();
            wiz.mainNic = mainNic.value;
            wiz.mainGw = "";
            var a = adapter(wiz.mainNic);
            if (a && a.gateways[0]) wiz.mainGw = a.gateways[0];
            render();
          });
          if (secNic) secNic.addEventListener("change", function () {
            readStep();
            wiz.secNic = secNic.value;
            wiz.secGw = "";
            var a = adapter(wiz.secNic);
            if (a && a.gateways[0]) wiz.secGw = a.gateways[0];
            render();
          });
          root.querySelectorAll("[data-wz]").forEach(function (b) {
            b.addEventListener("click", function () {
              var act = b.getAttribute("data-wz");
              if (act === "next") {
                readStep();
                if (wiz.mainNic && wiz.secNic && wiz.mainNic === wiz.secNic) { RT.toast(RT.t("wizard.sameNic"), "err"); return; }
                if (!wiz.mainGw || !wiz.secGw) { RT.toast(RT.t("wizard.noGateway"), "err"); return; }
                if (wiz.mainGw === wiz.secGw) { RT.toast(RT.t("wizard.sameGw"), "err"); return; }
                wiz.step = Math.min(3, wiz.step + 1);
                render();
              } else if (act === "back") { wiz.step = Math.max(1, wiz.step - 1); render(); }
              else if (act === "save") {
                if (wiz.mainNic && wiz.secNic && wiz.mainNic === wiz.secNic) { RT.toast(RT.t("wizard.sameNic"), "err"); return; }
                if (!wiz.mainGw || !wiz.secGw) { RT.toast(RT.t("wizard.noGateway"), "err"); return; }
                var body = {
                  mainGateway: wiz.mainGw, secondaryGateway: wiz.secGw,
                  mainNicName: wiz.mainNic, secondaryNicName: wiz.secNic,
                  mainGatewayMetric: wiz.mainMetric, secondaryGatewayMetric: wiz.secMetric,
                  customDns: wiz.dns, updateInterval: wiz.interval,
                  engineEnabled: wiz.engineOn, enableHostsSync: wiz.hostsSync, manageInterfaceMetric: wiz.manageMetric
                };
                b.disabled = true;
                RT.run(RT.api("/api/config", { method: "POST", body: body }), {
                  done: function () {
                    RT.closeModal();
                    RT.toast(RT.t("wizard.saved"), "ok");
                    RT.dirty = false;
                    RT.refresh();
                  },
                  failed: function () { b.disabled = false; }
                });
              }
            });
          });
        }
      });
    }
    render();
  };

  /* ---------------- routes loader ---------------- */
  RT.loadRoutes = function () {
    return RT.api("/api/routes").then(function (data) {
      RT.routesData = data && data.routes ? data.routes : data;
      if (RT.page === "routes" && !RT.modal) RT.renderPage();
    }).catch(function () { });
  };

  /* ---------------- logs loader ---------------- */
  RT.loadLogs = function (append) {
    if (RT.page !== "logs" || !RT.logs.live) return;
    var after = append ? RT.logs.after : 0;
    var limit = append ? 300 : 400;
    return RT.api("/api/logs?after=" + after + "&limit=" + limit).then(function (data) {
      var entries = data.entries || [];
      if (append) {
        var seen = {};
        RT.logs.entries.forEach(function (e) { seen[e.id] = true; });
        entries.forEach(function (e) { if (!seen[e.id]) RT.logs.entries.push(e); });
      } else RT.logs.entries = entries;
      if (RT.logs.entries.length > 2000) RT.logs.entries = RT.logs.entries.slice(-2000);
      RT.logs.after = data.lastId || RT.logs.after;
      RT.logs.loaded = true;
      if (RT.page === "logs") RT.updateLogView();
    }).catch(function () { });
  };

  /* ---------------- global events ---------------- */
  document.addEventListener("click", function (e) {
    var el = e.target.closest("[data-action]");
    if (!el) return;
    var action = el.getAttribute("data-action");
    if (action === "modal-close") { RT.closeModal(); return; }
    var fn = RT.actions[action];
    if (fn) {
      e.preventDefault();
      fn(el, e);
    }
  });

  document.addEventListener("click", function (e) {
    var tg = e.target.closest("[data-toggle]");
    if (!tg) return;
    var name = tg.getAttribute("data-toggle");
    tg.classList.toggle("on");
    var cfgKey = (name === "engineEnabled" || name === "processReconnect" || name === "enableHostsSync" || name === "enableDetailedLogging" || name === "manageInterfaceMetric" || name === "failoverToMain" || name === "autoFollowGateway");
    if (cfgKey) RT.dirty = true;
  });

  document.addEventListener("change", function (e) {
    var el = e.target;
    if (!el) return;
    if (el.id === "cfg-main-nic") {
      var a = findAdapter(el.value);
      var sel = document.getElementById("cfg-main-gw");
      if (sel) { sel.innerHTML = gatewayOptions(a, a && a.gateways[0] || ""); var c = document.getElementById("cfg-main-gw-custom"); if (c) { c.value = a && a.gateways[0] || ""; c.classList.toggle("hidden", !!(a && a.gateways[0])); } }
      RT.dirty = true;
    }
    if (el.id === "cfg-sec-nic") {
      var b = findAdapter(el.value);
      var sel2 = document.getElementById("cfg-sec-gw");
      if (sel2) { sel2.innerHTML = gatewayOptions(b, b && b.gateways[0] || ""); var c2 = document.getElementById("cfg-sec-gw-custom"); if (c2) { c2.value = b && b.gateways[0] || ""; c2.classList.toggle("hidden", !!(b && b.gateways[0])); } }
      RT.dirty = true;
    }
    if (el.id === "cfg-main-gw") {
      var cst = document.getElementById("cfg-main-gw-custom");
      if (cst && el.value === "__custom__") { cst.classList.remove("hidden"); cst.focus(); }
      else if (cst) cst.classList.add("hidden");
      RT.dirty = true;
    }
    if (el.id === "cfg-sec-gw") {
      var cst2 = document.getElementById("cfg-sec-gw-custom");
      if (cst2 && el.value === "__custom__") { cst2.classList.remove("hidden"); cst2.focus(); }
      else if (cst2) cst2.classList.add("hidden");
      RT.dirty = true;
    }
    if (/^cfg-|^eng-|wz-/.test(el.id || "")) RT.dirty = true;
  });

  document.addEventListener("input", function (e) {
    if (/^cfg-|^eng-|wz-/.test(e.target.id || "")) RT.dirty = true;
  });

  document.addEventListener("submit", function (e) {
    var form = e.target.closest("[data-form]");
    if (!form) return;
    e.preventDefault();
    var name = form.getAttribute("data-form");
    if (RT.forms[name]) RT.forms[name](form);
  });

  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape" && RT.modal) RT.closeModal();
  });

  document.addEventListener("visibilitychange", function () {
    if (!document.hidden) RT.refresh().catch(function () { });
  });

  document.getElementById("btn-lang").addEventListener("click", function () { RT.setLanguage(RT.lang === "zh-CN" ? "en-US" : "zh-CN"); });
  document.getElementById("btn-refresh").addEventListener("click", function () {
    RT.routesData = null;
    RT.refresh().then(function () { RT.toast(RT.t("toast.refreshed"), "ok"); }).catch(function () { });
  });
  document.getElementById("btn-wizard").addEventListener("click", function () { RT.openWizard(); });

  /* ---------------- pages registry ---------------- */
  window.Pages = window.Pages || {};

  /* register renderers from this file */
  window.Pages.dashboard = function () { return RT.dashboardPage(); };
  window.Pages.settings = function () { return RT.settingsPage(); };

  /* ---------------- boot ---------------- */
  var hashPage = (location.hash || "").replace("#", "");
  if (["dashboard", "targets", "excludes", "engine", "routes", "logs", "settings"].indexOf(hashPage) >= 0) RT.page = hashPage;
  window.addEventListener("hashchange", function () {
    var p = (location.hash || "").replace("#", "");
    if (p && p !== RT.page) {
      RT.page = p;
      RT.dirty = false;
      RT.renderShell();
      var hashContent = document.getElementById("content");
      if (hashContent) hashContent.scrollTop = 0;
      RT.renderPage();
      if (p === "routes") RT.loadRoutes();
      if (p === "logs") RT.loadLogs(false);
    }
  });
  RT.applyStaticI18n();
  RT.renderShell();
  var contentScroll = document.getElementById("content");
  if (contentScroll) contentScroll.addEventListener("scroll", function () { RT.lastUserScroll = Date.now(); }, { passive: true });
  document.getElementById("content").innerHTML = '<div class="content-inner"><div class="card card-body"><div class="skeleton" style="width:40%;margin-bottom:10px"></div><div class="skeleton" style="width:75%"></div></div></div>';
  RT.refresh().then(function () {
    RT.renderPage();
    RT.applyStaticI18n();
  }).catch(function () {
    RT.renderPage();
  });
  setInterval(function () {
    if (document.hidden) return;
    RT.refresh().catch(function () { });
  }, 2600);
})();

