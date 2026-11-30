/* RouteSplit pages: targets, exclusions, engine, routes, logs */
(function () {
  "use strict";
  var RT = window.RT;
  var Pages = window.Pages;

  function nowStr() { return new Date().toISOString(); }
  function gwBadge(gw) {
    return '<span class="badge ' + (gw === "MainGateway" ? "info" : "violet") + '">' + RT.gatewayLabel(gw) + "</span>";
  }
  function actionBtn(icon, action, attrs, title, cls) {
    return '<button class="icon-btn ' + (cls || "") + '" data-action="' + action + '" ' + (attrs || "") +
      ' title="' + RT.attr(title || "") + '"><svg class="icon"><use href="#' + icon + '"/></svg></button>';
  }
  function empty(icon, title, sub, btn) {
    return '<div class="empty"><svg class="icon"><use href="#' + icon + '"/></svg><div class="empty-title">' + RT.esc(title) +
      '</div><div class="empty-sub">' + RT.esc(sub) + "</div>" + (btn || "") + "</div>";
  }

  /* =====================================================================
     TARGETS
     ===================================================================== */
  Pages.targets = function () {
    var s = RT.state;
    if (!s) return "";
    var q = (RT.ui.targetQuery || "").toLowerCase();
    var filter = RT.ui.targetFilter || "all";
    var list = (s.targets || []).filter(function (t) {
      if (filter !== "all" && t.type !== filter) return false;
      if (!q) return true;
      var hay = [t.value, t.processName, t.processPath, t.note, t.lastResolvedIps].join(" ").toLowerCase();
      return hay.indexOf(q) >= 0;
    });
    var chips = [["all", "targets.filter.all"], ["domain", "targets.filter.domain"], ["ip", "targets.filter.ip"], ["process", "targets.filter.process"]];
    var seg = chips.map(function (c) {
      return '<button class="seg-btn' + (filter === c[0] ? " active" : "") + '" data-action="target-filter" data-filter="' + c[0] + '">' + RT.t(c[1]) + "</button>";
    }).join("");

    var toolbar = '<div class="toolbar"><div class="seg">' + seg + "</div>" +
      '<div class="search"><svg class="icon"><use href="#i-search"/></svg><input class="input" id="target-search" placeholder="' +
      RT.attr(RT.t("targets.searchPlaceholder")) + '" value="' + RT.attr(RT.ui.targetQuery || "") + '"></div>' +
      '<div class="spacer"></div>' +
      '<button class="btn" data-action="target-import-open"><svg class="icon"><use href="#i-upload"/></svg>' + RT.t("targets.import") + "</button>" +
      '<button class="btn" data-action="apply"><svg class="icon"><use href="#i-zap"/></svg>' + RT.t("targets.apply") + "</button>" +
      '<button class="btn btn-primary" data-action="target-add"><svg class="icon"><use href="#i-plus"/></svg>' + RT.t("targets.add") + "</button></div>";

    var body;
    if (!(s.targets || []).length) {
      body = empty("i-target", RT.t("targets.empty"), RT.t("targets.emptySub"),
        '<button class="btn btn-primary" data-action="target-add" style="margin-top:8px">' + RT.t("targets.add") + "</button>");
    } else if (!list.length) {
      body = empty("i-search", RT.t("targets.noMatch"), "");
    } else {
      var rows = list.map(function (t) {
        var isProc = t.type === "process";
        var main = isProc ? (t.processName || t.value) : t.value;
        var sub = isProc ? (t.processPath || "") : (t.note || "");
        var ips = (t.lastResolvedIps || "").split(",").filter(Boolean);
        var ipText = ips.length ? ips.slice(0, 3).join(", ") + (ips.length > 3 ? " +" + (ips.length - 3) : "") : (t.wildcard ? RT.t("targets.wildcardHint") : "—");
        var errShort = t.lastError ? (t.lastError.length > 54 ? t.lastError.substring(0, 54) + "…" : t.lastError) : "";
        var resolve = t.type === "domain"
          ? RT.t("targets.resolve." + (t.resolveMode || "auto").toLowerCase()) + (t.useCustomDns ? " · custom" : "")
          : "—";
        return '<tr class="' + (t.enabled ? "" : "disabled") + '">' +
          "<td>" + RT.statusBadge(t.lastStatus) + (errShort ? '<div class="cell-sub" title="' + RT.attr(t.lastError) + '">' + RT.esc(errShort) + "</div>" : "") + "</td>" +
          '<td><div class="cell-main">' + RT.esc(main) + "</div>" + (sub ? '<div class="cell-sub">' + RT.esc(sub) + "</div>" : "") + "</td>" +
          '<td><span class="badge gray">' + RT.typeLabel(t.type) + "</span>" + (t.wildcard ? ' <span class="badge violet">*</span>' : "") + "</td>" +
          "<td>" + gwBadge(t.gateway) + "</td>" +
          '<td class="small muted">' + RT.esc(resolve) + "</td>" +
          '<td class="mono small">' + RT.esc(ipText) + "</td>" +
          '<td class="nowrap small muted">' + (t.lastUpdateTime ? RT.esc(t.lastUpdateTime) + '<div class="cell-sub">' + RT.fmtAgo(t.lastUpdateTime) + "</div>" : "—") + "</td>" +
          '<td><div class="actions">' +
            '<button class="switch sm ' + (t.enabled ? "on" : "") + '" data-action="target-toggle" data-id="' + t.id + '" title="' + RT.attr(t.enabled ? RT.t("common.disable") : RT.t("common.enable")) + '"></button>' +
            actionBtn("i-edit", "target-edit", 'data-id="' + t.id + '"', RT.t("common.edit")) +
            actionBtn("i-trash", "target-delete", 'data-id="' + t.id + '"', RT.t("common.delete"), "danger") +
          "</div></td></tr>";
      }).join("");
      body = '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-target"/></svg>' +
        RT.t("targets.title") + '<span class="badge gray">' + list.length + "</span></div>" +
        '<div class="card-sub">' + RT.t("targets.liveApplyHint") + "</div></div>" +
        '<div class="table-wrap" style="max-height:calc(100vh - 250px)"><table class="table"><thead><tr>' +
        "<th>" + RT.t("targets.col.status") + "</th><th>" + RT.t("targets.col.target") + "</th><th>" + RT.t("targets.col.type") + "</th>" +
        "<th>" + RT.t("targets.col.gateway") + "</th><th>" + RT.t("targets.col.resolve") + "</th><th>" + RT.t("targets.col.resolved") + "</th>" +
        "<th>" + RT.t("targets.col.updated") + "</th><th class=\"right\">" + RT.t("targets.col.actions") + "</th></tr></thead><tbody>" + rows + "</tbody></table></div></div>";
    }
    return toolbar + body;
  };

  RT.actions["target-filter"] = function (el) {
    RT.ui.targetFilter = el.getAttribute("data-filter");
    RT.renderPage();
  };

  RT.actions["target-add"] = function () { RT.openTargetModal(null); };
  RT.actions["target-edit"] = function (el) {
    var id = parseInt(el.getAttribute("data-id"), 10);
    var t = (RT.state.targets || []).filter(function (x) { return x.id === id; })[0];
    if (t) RT.openTargetModal(t);
  };
  RT.actions["target-toggle"] = function (el) {
    var id = parseInt(el.getAttribute("data-id"), 10);
    var t = (RT.state.targets || []).filter(function (x) { return x.id === id; })[0];
    if (!t) return;
    var enabled = !t.enabled;
    RT.run(RT.api("/api/targets/" + id, { method: "PUT", body: { enabled: enabled } }), {
      toast: enabled ? RT.t("targets.toggleOn") : RT.t("targets.toggleOff"),
      done: function () { RT.refresh(); }
    });
  };
  RT.actions["target-delete"] = function (el) {
    var id = parseInt(el.getAttribute("data-id"), 10);
    var t = (RT.state.targets || []).filter(function (x) { return x.id === id; })[0];
    if (!t) return;
    var name = t.type === "process" ? (t.processName || t.value) : t.value;
    RT.confirm({ title: RT.t("common.delete"), message: RT.t("targets.deleteConfirm", { name: name }), danger: true, confirmText: RT.t("common.delete") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/targets/" + id, { method: "DELETE" }), { toast: RT.t("targets.deleted"), done: function () { RT.refresh(); } });
      });
  };

  document.addEventListener("input", function (e) {
    if (e.target && e.target.id === "target-search") {
      RT.ui.targetQuery = e.target.value;
      RT.renderPage();
    }
    if (e.target && e.target.id === "log-search") {
      RT.ui.logQuery = e.target.value;
      RT.updateLogView();
    }
  });

  /* ---------------- target editor ---------------- */
  RT.openTargetModal = function (target) {
    var editing = !!target;
    var state = {
      type: target ? target.type : "domain",
      gateway: target ? target.gateway : "SecondaryGateway",
      process: target && target.type === "process" ? { name: target.processName, path: target.processPath || target.value } : null,
      useCustomDns: target ? !!target.useCustomDns : false,
      includeSubdomains: target ? !!target.includeSubdomains : false
    };
    function typeSeg() {
      return [["domain", "targets.form.domain", "i-globe"], ["ip", "targets.form.ip", "i-route"], ["process", "targets.form.process", "i-engine"]].map(function (t) {
        return '<button type="button" class="seg-btn' + (state.type === t[0] ? " active" : "") + '" data-tt="' + t[0] + '"' + (editing ? " disabled" : "") + ">" + RT.t(t[1]) + "</button>";
      }).join("");
    }
    function gwSeg() {
      return [["MainGateway", "common.main"], ["SecondaryGateway", "common.secondary"]].map(function (g) {
        return '<button type="button" class="seg-btn' + (state.gateway === g[0] ? " active" : "") + '" data-tg="' + g[0] + '">' + RT.t(g[1]) + "</button>";
      }).join("");
    }
    function resolveSelect() {
      var mode = target ? target.resolveMode : "Auto";
      return '<select class="select" id="t-resolve">' +
        '<option value="Auto"' + (mode === "Auto" ? " selected" : "") + ">" + RT.t("targets.resolve.auto") + "</option>" +
        '<option value="Main"' + (mode === "Main" ? " selected" : "") + ">" + RT.t("targets.resolve.main") + "</option>" +
        '<option value="Secondary"' + (mode === "Secondary" ? " selected" : "") + ">" + RT.t("targets.resolve.secondary") + "</option></select>";
    }
    var body =
      '<input type="hidden" id="t-id" value="' + (editing ? target.id : "") + '">' +
      '<div class="form-section">' +
        '<div class="field"><label>' + RT.t("targets.form.type") + '</label><div class="seg" id="t-type">' + typeSeg() + "</div></div>" +
        '<div class="field" id="t-value-wrap"><label id="t-value-label">' + RT.t("targets.form.value") + '</label>' +
          '<input class="input mono" id="t-value" value="' + (editing ? RT.attr(target.value) : "") + '" placeholder="' + RT.attr(RT.t("targets.placeholder.domain")) + '"></div>' +
        '<div class="field hidden" id="t-process-wrap"><label>' + RT.t("targets.form.process") + '</label>' +
          '<div class="input-group"><input class="input mono" id="t-process-path" readonly value="' + (state.process && state.process.path ? RT.attr(state.process.path) : "") + '" placeholder="' + RT.attr(RT.t("targets.placeholder.process")) + '">' +
          '<button type="button" class="btn" id="t-pick">' + RT.t("targets.pickProcess") + "</button></div>" +
          '<div class="small muted" id="t-process-name">' + (state.process ? RT.esc((state.process.name || "") + " · " + (state.process.path || "")) : RT.t("targets.noProcess")) + "</div></div>" +
        '<div class="form-grid">' +
          '<div class="field"><label>' + RT.t("targets.form.gateway") + '</label><div class="seg" id="t-gw">' + gwSeg() + "</div></div>" +
          '<div class="field" id="t-resolve-wrap"><label>' + RT.t("targets.form.resolveMode") + '</label>' + resolveSelect() +
            '<div class="range-note">' + RT.t("targets.form.resolveHint") + "</div></div>" +
          '<div class="field full" id="t-sub-wrap"><label class="check"><input type="checkbox" id="t-subdomains"' + (state.includeSubdomains ? " checked" : "") + '><span>' + RT.t("targets.form.includeSubdomains") + '</span></label><div class="range-note">' + RT.t("targets.form.includeSubdomainsHint") + "</div></div>" +
          '<div class="field full" id="t-dns-wrap"><label class="check"><input type="checkbox" id="t-dns"' + (state.useCustomDns ? " checked" : "") + '><span>' + RT.t("targets.form.customDns") + "</span></label></div>" +
          '<div class="field full"><label>' + RT.t("targets.form.note") + " <span class=\"hint\">" + RT.t("common.optional") + '</span></label><input class="input" id="t-note" value="' + (editing ? RT.attr(target.note || "") : "") + '"></div>' +
          '<div class="field full"><label class="check"><input type="checkbox" id="t-enabled"' + (!editing || target.enabled ? " checked" : "") + '><span>' + RT.t("targets.form.enabled") + "</span></label></div>" +
        "</div></div>";

    function paint() {
      var isDomain = state.type === "domain";
      var isProc = state.type === "process";
      var vw = document.getElementById("t-value-wrap");
      var pw = document.getElementById("t-process-wrap");
      if (vw) vw.classList.toggle("hidden", isProc);
      if (pw) pw.classList.toggle("hidden", !isProc);
      var rw = document.getElementById("t-resolve-wrap");
      var dw = document.getElementById("t-dns-wrap");
      var sw = document.getElementById("t-sub-wrap");
      if (rw) rw.classList.toggle("hidden", !isDomain);
      if (dw) dw.classList.toggle("hidden", !isDomain);
      if (sw) sw.classList.toggle("hidden", !isDomain);
      var lab = document.getElementById("t-value-label");
      if (lab) lab.textContent = state.type === "ip" ? RT.t("targets.form.ip") : RT.t("targets.form.value");
      var input = document.getElementById("t-value");
      if (input) {
        input.placeholder = RT.t(state.type === "ip" ? "targets.placeholder.ip" : "targets.placeholder.domain");
        input.classList.toggle("mono", true);
      }
      document.querySelectorAll("#t-type .seg-btn").forEach(function (b) { b.classList.toggle("active", b.getAttribute("data-tt") === state.type); });
      document.querySelectorAll("#t-gw .seg-btn").forEach(function (b) { b.classList.toggle("active", b.getAttribute("data-tg") === state.gateway); });
    }

    RT.openModal({
      size: "lg",
      title: editing ? RT.t("targets.edit") : RT.t("targets.add"),
      sub: RT.t("targets.liveApplyHint"),
      body: body,
      footer: '<div class="spacer"></div><button class="btn" data-action="modal-close">' + RT.t("common.cancel") + "</button>" +
        '<button class="btn btn-primary" id="t-save">' + RT.t("common.save") + "</button>",
      onOpen: function () {
        paint();
        document.querySelectorAll("#t-type .seg-btn").forEach(function (b) {
          b.addEventListener("click", function () { state.type = b.getAttribute("data-tt"); paint(); });
        });
        document.querySelectorAll("#t-gw .seg-btn").forEach(function (b) {
          b.addEventListener("click", function () { state.gateway = b.getAttribute("data-tg"); paint(); });
        });
        var pick = document.getElementById("t-pick");
        if (pick) pick.addEventListener("click", function () {
          RT.openProcessPicker(function (p) {
            state.process = p;
            var path = document.getElementById("t-process-path");
            var nm = document.getElementById("t-process-name");
            if (path) path.value = p.path || p.name;
            if (nm) nm.textContent = p.name + " · " + (p.path || "");
          });
        });
        document.getElementById("t-save").addEventListener("click", function () {
          var id = document.getElementById("t-id").value;
          var bodyObj = {
            type: state.type,
            gateway: state.gateway,
            enabled: document.getElementById("t-enabled").checked,
            note: document.getElementById("t-note").value,
            useCustomDns: document.getElementById("t-dns") ? document.getElementById("t-dns").checked : false,
            includeSubdomains: state.type === "domain" && document.getElementById("t-subdomains") ? document.getElementById("t-subdomains").checked : false,
            resolveMode: document.getElementById("t-resolve") ? document.getElementById("t-resolve").value : "Auto"
          };
          if (state.type === "process") {
            if (!state.process) { RT.toast(RT.t("error.target.processEmpty"), "err"); return; }
            bodyObj.value = state.process.path || state.process.name;
            bodyObj.processName = state.process.name;
            bodyObj.processPath = state.process.path || "";
          } else {
            bodyObj.value = document.getElementById("t-value").value.trim();
            if (!bodyObj.value) { RT.toast(RT.t("error.target.valueEmpty"), "err"); return; }
          }
          var btn = document.getElementById("t-save");
          btn.disabled = true;
          var p = id
            ? RT.api("/api/targets/" + id, { method: "PUT", body: bodyObj })
            : RT.api("/api/targets", { method: "POST", body: bodyObj });
          RT.run(p, {
            done: function () { RT.closeModal(); RT.toast(RT.t("targets.saved"), "ok"); RT.refresh(); },
            failed: function () { btn.disabled = false; }
          });
        });
      }
    });
  };

  /* ---------------- process picker ---------------- */
  RT.openProcessPicker = function (cb) {
    var all = false;
    var procs = [];
    var selected = null;
    var query = "";
    var root = null;

    function filtered() {
      var q = query.toLowerCase();
      return procs.filter(function (p) {
        if (!q) return true;
        return (p.name + " " + p.path + " " + p.pid).toLowerCase().indexOf(q) >= 0;
      });
    }
    function paintList() {
      var list = filtered();
      var host = root.querySelector("#picker-list");
      var count = root.querySelector("#picker-count");
      var selBtn = root.querySelector("#picker-ok");
      if (count) count.textContent = list.length + " / " + procs.length;
      if (selBtn) selBtn.disabled = !selected;
      if (!list.length) { host.innerHTML = empty("i-search", RT.t("targets.noMatch"), ""); return; }
      host.innerHTML = '<div class="picker-head"><div>' + RT.t("targets.form.process") + "</div><div>PID</div><div>" + RT.t("common.path") + "</div></div>" +
        list.slice(0, 800).map(function (p) {
          return '<div class="picker-row' + (selected && selected.pid === p.pid ? " sel" : "") + '" data-pid="' + p.pid + '">' +
            '<div class="nm">' + RT.esc(p.name) + "</div><div class=\"pid\">" + p.pid + "</div>" +
            '<div class="pth">' + RT.esc(p.path || "—") + "</div></div>";
        }).join("");
      host.querySelectorAll(".picker-row").forEach(function (row) {
        var pid = parseInt(row.getAttribute("data-pid"), 10);
        row.addEventListener("click", function () {
          selected = procs.filter(function (x) { return x.pid === pid; })[0];
          paintList();
        });
        row.addEventListener("dblclick", function () {
          selected = procs.filter(function (x) { return x.pid === pid; })[0];
          if (selected && cb) { closePicker(); cb(selected); }
        });
      });
    }
    function load() {
      root.querySelector("#picker-list").innerHTML = '<div class="empty"><div class="spinner"></div>' + RT.t("common.loading") + "</div>";
      RT.api("/api/system/processes?all=" + (all ? "1" : "0")).then(function (data) {
        procs = data.processes || [];
        paintList();
      }).catch(function (err) { RT.toast(RT.errorText(err), "err"); });
    }
    var pickerBody = '<div class="picker">' +
      '<div class="picker-tools"><div class="search"><svg class="icon"><use href="#i-search"/></svg><input class="input" id="picker-search" placeholder="' + RT.attr(RT.t("targets.searchProcess")) + '"></div>' +
      '<label class="check"><input type="checkbox" id="picker-all"><span>' + RT.t("common.all") + " PID</span></label>" +
      '<span class="spacer"></span><span class="muted small" id="picker-count">0</span>' +
      '<button class="btn btn-sm" id="picker-refresh">' + RT.t("common.refresh") + "</button></div>" +
      '<div class="picker-list" id="picker-list"></div></div>';

    // Use a separate overlay instead of replacing #modal-root: the target
    // editor must stay alive underneath so the selected process can be saved.
    var layer = document.createElement("div");
    layer.className = "modal-layer";
    layer.innerHTML =
      '<div class="modal-overlay" data-picker-overlay style="z-index:110">' +
        '<div class="modal xl" role="dialog" aria-modal="true">' +
          '<div class="modal-head"><div><h3>' + RT.t("targets.pickProcess") + "</h3><p>" + RT.t("targets.selectedProcess") + "</p></div>" +
            '<button class="icon-btn" id="picker-x" title="' + RT.attr(RT.t("common.close")) + '"><svg class="icon"><use href="#i-x"/></svg></button></div>' +
          '<div class="modal-body">' + pickerBody + "</div>" +
          '<div class="modal-foot"><div class="spacer"></div><button class="btn" id="picker-cancel">' + RT.t("common.cancel") + "</button>" +
            '<button class="btn btn-primary" id="picker-ok" disabled>' + RT.t("common.select") + "</button></div>" +
        "</div></div>";
    document.body.appendChild(layer);
    root = layer;
    function closePicker() {
      document.removeEventListener("keydown", onPickerKey, true);
      if (layer.parentNode) layer.parentNode.removeChild(layer);
    }
    function onPickerKey(e) {
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closePicker(); }
    }
    document.addEventListener("keydown", onPickerKey, true);
    layer.querySelector("[data-picker-overlay]").addEventListener("mousedown", function (e) {
      if (e.target === layer.querySelector("[data-picker-overlay]")) closePicker();
    });
    layer.querySelector("#picker-x").addEventListener("click", closePicker);
    layer.querySelector("#picker-cancel").addEventListener("click", closePicker);
    layer.querySelector("#picker-search").addEventListener("input", function (e) { query = e.target.value; paintList(); });
    layer.querySelector("#picker-all").addEventListener("change", function (e) { all = e.target.checked; selected = null; load(); });
    layer.querySelector("#picker-refresh").addEventListener("click", function () { load(); });
    layer.querySelector("#picker-ok").addEventListener("click", function () {
      if (selected && cb) { closePicker(); cb(selected); }
    });
    load();
  };

  /* ---------------- targets import ---------------- */
  RT.actions["target-import-open"] = function () {
    RT.openModal({
      size: "lg",
      title: RT.t("targets.importTitle"),
      sub: RT.t("targets.importHint"),
      body: '<div class="form-section">' +
        '<textarea class="textarea" id="imp-targets-text" style="min-height:190px" placeholder="' + RT.attr(RT.t("targets.importPlaceholder")) + '"></textarea>' +
        '<div class="form-grid"><div class="field"><label>' + RT.t("targets.importGateway") + '</label><select class="select" id="imp-targets-gw">' +
          '<option value="SecondaryGateway">' + RT.t("common.secondary") + "</option><option value=\"MainGateway\">" + RT.t("common.main") + "</option></select></div>" +
        '<div class="field"><label>' + RT.t("targets.importFile") + '</label><input type="file" id="imp-targets-file" accept=".txt,.csv,.json" class="input" style="padding-top:6px"></div></div></div>',
      footer: '<div class="spacer"></div><button class="btn" data-action="modal-close">' + RT.t("common.cancel") + "</button>" +
        '<button class="btn btn-primary" id="imp-targets-run">' + RT.t("common.import") + "</button>",
      onOpen: function () {
        document.getElementById("imp-targets-file").addEventListener("change", function (e) {
          var f = e.target.files && e.target.files[0];
          if (!f) return;
          var reader = new FileReader();
          reader.onload = function () { document.getElementById("imp-targets-text").value = String(reader.result || ""); };
          reader.readAsText(f, "utf-8");
        });
        document.getElementById("imp-targets-run").addEventListener("click", function () {
          var text = document.getElementById("imp-targets-text").value;
          if (!text.trim()) { RT.toast(RT.t("error.target.valueEmpty"), "err"); return; }
          var gw = document.getElementById("imp-targets-gw").value;
          var btn = this;
          btn.disabled = true;
          RT.run(RT.api("/api/targets/import", { method: "POST", body: { text: text, gateway: gw } }), {
            done: function (data) {
              RT.closeModal();
              RT.toast(RT.t("targets.importResult", { added: data.added, skipped: data.skipped, invalid: (data.invalid || []).length }), "ok");
              if (data.invalid && data.invalid.length) {
                RT.openModal({ title: RT.t("targets.invalidLines"), size: "lg", body: '<pre style="white-space:pre-wrap;font-size:12px;margin:0">' + RT.esc(data.invalid.join("\n")) + "</pre>" });
              }
              RT.refresh();
            },
            failed: function () { btn.disabled = false; }
          });
        });
      }
    });
  };

  /* =====================================================================
     EXCLUSIONS
     ===================================================================== */
  Pages.excludes = function () {
    var s = RT.state;
    if (!s) return "";
    var list = s.excludes || [];
    var toolbar = '<div class="toolbar">' +
      '<input class="input mono" id="exclude-input" style="max-width:330px" placeholder="' + RT.attr(RT.t("excludes.addPlaceholder")) + '">' +
      '<button class="btn" data-action="exclude-add">' + RT.t("excludes.add") + "</button>" +
      '<div class="spacer"></div>' +
      '<button class="btn" data-action="exclude-import-open"><svg class="icon"><use href="#i-upload"/></svg>' + RT.t("excludes.import") + "</button>" +
      '<button class="btn btn-primary" data-action="exclude-apply"><svg class="icon"><use href="#i-check"/></svg>' + RT.t("excludes.apply") + "</button>" +
      '<button class="btn btn-danger" data-action="exclude-clear"><svg class="icon"><use href="#i-trash"/></svg>' + RT.t("excludes.clear") + "</button></div>";

    var html = RT.banner("info", "i-shield", RT.t("excludes.banner") + '<div class="small muted" style="margin-top:4px">' + RT.t("excludes.applyHint") + "</div>");
    if (s.exclusionsPaused) {
      html += RT.banner("warn", "i-alert", "<strong>" + RT.t("excludes.paused") + "</strong>" +
        '<div style="margin-top:8px"><button class="btn btn-sm btn-primary" data-action="exclude-apply">' + RT.t("excludes.resume") + "</button></div>");
    }
    html += toolbar;
    html += '<div class="grid" style="grid-template-columns:minmax(0,1fr) 320px">';
    if (!list.length) {
      html += '<div class="card">' + empty("i-shield", RT.t("excludes.empty"), RT.t("excludes.emptySub"),
        '<button class="btn btn-primary" data-action="exclude-import-open" style="margin-top:8px">' + RT.t("excludes.import") + "</button>") + "</div>";
    } else {
      var rows = list.map(function (e) {
        var src = e.source || "manual";
        var srcLabel = (src === "default" ? RT.t("excludes.sourceDefault") : (src === "legacy" ? RT.t("excludes.sourceLegacy") : RT.t("excludes.sourceManual")));
        var ips = (e.lastResolvedIps || "").split(",").filter(Boolean);
        var ipText = ips.length ? ips[0] + (ips.length > 1 ? " +" + (ips.length - 1) : "") : "—";
        return '<tr class="' + (e.enabled ? "" : "disabled") + '">' +
          "<td>" + RT.statusBadge(e.lastStatus) + "</td>" +
          '<td><div class="cell-main mono">' + RT.esc(e.pattern) + "</div></td>" +
          '<td><span class="badge ' + (e.wildcard ? "violet" : "gray") + '">' + (e.wildcard ? RT.t("excludes.wildcard") : RT.t("excludes.exact")) + "</span></td>" +
          '<td class="small muted">' + RT.esc(srcLabel) + "</td>" +
          '<td class="mono small">' + RT.esc(ipText) + "</td>" +
          '<td><div class="actions">' +
            '<button class="switch sm ' + (e.enabled ? "on" : "") + '" data-action="exclude-toggle" data-id="' + e.id + '"></button>' +
            actionBtn("i-trash", "exclude-delete", 'data-id="' + e.id + '"', RT.t("common.delete"), "danger") +
          "</div></td></tr>";
      }).join("");
      html += '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-shield"/></svg>' + RT.t("excludes.title") +
        '<span class="badge gray">' + list.length + '</span></div><div class="card-sub">' + RT.t("excludes.applyHint") + "</div></div>" +
        '<div class="table-wrap" style="max-height:calc(100vh - 330px)"><table class="table"><thead><tr><th style="width:78px">' + RT.t("common.status") + "</th><th>" + RT.t("excludes.col.rule") +
        "</th><th style=\"width:74px\">" + RT.t("excludes.col.type") + "</th><th style=\"width:64px\">" + RT.t("excludes.col.source") + "</th><th>" + RT.t("targets.col.resolved") +
        "</th><th class=\"right\" style=\"width:88px\">" + RT.t("common.actions") + "</th></tr></thead><tbody>" + rows + "</tbody></table></div></div>";
    }
    var hosts = s.hosts || {};
    html += '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-globe"/></svg>' + RT.t("excludes.hostsCard") + "</div>" +
      '<span class="badge ' + (hosts.blockPresent ? "ok" : "gray") + '">' + (hosts.blockPresent ? RT.t("status.Applied") : RT.t("common.pending")) + "</span></div>" +
      '<div class="card-body"><div class="counters" style="grid-template-columns:1fr 1fr">' +
        '<div class="counter"><div class="n">' + RT.fmtNum(hosts.entryCount) + '</div><div class="l">' + RT.t("dash.hostsEntries") + "</div></div>" +
        '<div class="counter"><div class="n" style="font-size:13px">' + (hosts.lastUpdated ? RT.esc(hosts.lastUpdated.substring(0, 10)) : "—") + '</div><div class="l">' + RT.t("excludes.hostsUpdated") + "</div></div>" +
      "</div>" +
      '<div class="small muted" style="margin-top:14px">' + RT.t("excludes.hostsPath") + "</div>" +
      '<div class="code-line" style="margin-top:6px"><span style="flex:1">' + RT.esc(hosts.path || "") + "</span>" +
      '<button class="icon-btn" data-action="copy" data-copy="' + RT.attr(hosts.path || "") + '"><svg class="icon"><use href="#i-copy"/></svg></button></div>' +
      '<div class="small muted" style="margin-top:14px;line-height:1.6">' + RT.t("excludes.sub") + "</div></div></div>";
    html += "</div>";
    return html;
  };

  RT.actions["exclude-add"] = function () {
    var input = document.getElementById("exclude-input");
    var value = input ? input.value.trim() : "";
    if (!value) { RT.toast(RT.t("error.exclude.empty"), "err"); return; }
    RT.run(RT.api("/api/excludes", { method: "POST", body: { pattern: value } }), {
      done: function () { if (input) input.value = ""; RT.toast(RT.t("excludes.saved"), "ok"); RT.refresh(); }
    });
  };
  RT.actions["exclude-toggle"] = function (el) {
    var id = parseInt(el.getAttribute("data-id"), 10);
    var e = (RT.state.excludes || []).filter(function (x) { return x.id === id; })[0];
    if (!e) return;
    RT.run(RT.api("/api/excludes/" + id, { method: "PUT", body: { enabled: !e.enabled } }), {
      toast: e.enabled ? RT.t("excludes.toggleOff") : RT.t("excludes.toggleOn"),
      done: function () { RT.refresh(); }
    });
  };
  RT.actions["exclude-delete"] = function (el) {
    var id = parseInt(el.getAttribute("data-id"), 10);
    var e = (RT.state.excludes || []).filter(function (x) { return x.id === id; })[0];
    if (!e) return;
    RT.confirm({ title: RT.t("common.delete"), message: RT.t("excludes.deleteConfirm", { pattern: e.pattern }), danger: true, confirmText: RT.t("common.delete") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/excludes/" + id, { method: "DELETE" }), { toast: RT.t("excludes.deleted"), done: function () { RT.refresh(); } });
      });
  };
  RT.actions["exclude-apply"] = function () {
    RT.run(RT.api("/api/excludes/apply", { method: "POST", body: {} }), { toast: RT.t("excludes.applied"), done: function () { setTimeout(function () { RT.refresh(); }, 900); } });
  };
  RT.actions["exclude-clear"] = function () {
    RT.confirm({ title: RT.t("excludes.clear"), message: RT.t("excludes.clearConfirm"), danger: true, confirmText: RT.t("excludes.clear") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/excludes/clear", { method: "POST", body: {} }), { toast: RT.t("excludes.cleared"), done: function () { RT.refresh(); } });
      });
  };

  document.addEventListener("keydown", function (e) {
    if (e.key === "Enter" && e.target && e.target.id === "exclude-input") {
      e.preventDefault();
      RT.actions["exclude-add"]();
    }
  });

  RT.actions["exclude-import-open"] = function () {
    RT.openModal({
      size: "lg",
      title: RT.t("excludes.importTitle"),
      sub: RT.t("excludes.importHint"),
      body: '<div class="form-section">' +
        '<div class="section-title" style="margin-top:6px">' + RT.t("excludes.paste") + '</div>' +
        '<textarea class="textarea" id="exc-import-text" style="min-height:130px" placeholder="' + RT.attr(RT.t("excludes.importPlaceholder")) + '"></textarea>' +
        '<div class="row"><input type="file" id="exc-import-file" accept=".txt,.csv,.json" class="input" style="max-width:280px;padding-top:6px">' +
        '<button class="btn" id="exc-import-run">' + RT.t("common.import") + "</button></div></div>",
      onOpen: function () {
        document.getElementById("exc-import-file").addEventListener("change", function (e) {
          var f = e.target.files && e.target.files[0];
          if (!f) return;
          var reader = new FileReader();
          reader.onload = function () { document.getElementById("exc-import-text").value = String(reader.result || ""); };
          reader.readAsText(f, "utf-8");
        });
        document.getElementById("exc-import-run").addEventListener("click", function () {
          var text = document.getElementById("exc-import-text").value;
          if (!text.trim()) { RT.toast(RT.t("error.exclude.empty"), "err"); return; }
          var btn = this;
          btn.disabled = true;
          RT.run(RT.api("/api/excludes/import", { method: "POST", body: { text: text } }), {
            done: function (data) {
              RT.closeModal();
              RT.toast(RT.t("excludes.importResult", { added: data.added, skipped: data.skipped, invalid: (data.invalid || []).length }), "ok");
              RT.refresh();
            },
            failed: function () { btn.disabled = false; }
          });
        });
      }
    });
  };

  /* =====================================================================
     ENGINE
     ===================================================================== */
  Pages.engine = function () {
    var s = RT.state;
    if (!s) return "";
    var eng = s.engine;
    var filter = RT.ui.engineKind || "all";
    var recent = (eng.recent || []).filter(function (r) { return filter === "all" || r.kind === filter; });
    var rows = recent.slice(0, 80).map(function (r) {
      var kc = r.kind === "exclude" ? "warn" : (r.kind === "process" ? "violet" : (r.kind === "none" ? "gray" : "info"));
      return "<tr><td class=\"nowrap mono\">" + RT.esc(r.time) + "</td>" +
        '<td><div class="cell-main">' + RT.esc(r.process || "—") + '</div><div class="cell-sub">PID ' + RT.esc(r.pid) + "</div></td>" +
        '<td><div class="cell-main">' + RT.esc(r.query || "—") + '</div><div class="cell-sub mono">' + RT.esc(r.ips || "") + "</div></td>" +
        '<td><span class="badge ' + kc + '">' + RT.t("engine.kind." + (r.kind || "none")) + "</span></td>" +
        '<td class="small muted">' + RT.t("engine.action." + (r.action || "no-match")) + "</td></tr>";
    }).join("");
    var kindChips = [["all", "engine.filter.all"], ["domain", "engine.kind.domain"], ["wildcard", "engine.kind.wildcard"], ["ip", "engine.kind.ip"], ["process", "engine.kind.process"], ["exclude", "engine.kind.exclude"]]
      .map(function (c) { return '<button class="chip' + (filter === c[0] ? " active" : "") + '" data-action="engine-filter" data-kind="' + c[0] + '">' + RT.t(c[1]) + "</button>"; }).join("");
    var cfg = s.config;

    var html = "";
    if (!s.configReady) html += RT.banner("warn", "i-alert", "<strong>" + RT.t("dash.configMissing") + "</strong><div style=\"margin-top:8px\"><button class=\"btn btn-sm btn-primary\" data-action=\"wizard\">" + RT.t("wizard.open") + "</button></div>");
    html += '<div class="grid grid-3">' +
      '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-engine"/></svg>' + RT.t("engine.title") + "</div>" + RT.modeBadge(eng.mode) + "</div>" +
      '<div class="card-body"><div class="info-list">' +
        RT.infoRow(RT.t("common.status"), eng.running ? '<span class="badge ok">' + RT.t("common.running") + "</span>" : '<span class="badge gray">' + RT.t("common.stopped") + "</span>") +
        RT.infoRow(RT.t("engine.mode"), RT.modeLabel(eng.mode)) +
        RT.infoRow(RT.t("common.uptime"), RT.fmtDur(eng.uptimeSeconds)) +
        RT.infoRow(RT.t("engine.lastEvent"), RT.fmtTime(eng.lastEventAt)) +
        RT.infoRow(RT.t("engine.lastApply"), RT.fmtTime(eng.lastApplyAt) + '<div class="cell-sub">' + RT.esc(eng.lastApplyResult || "") + "</div>") +
        RT.infoRow(RT.t("engine.queue"), RT.fmtNum(eng.queueDepth)) +
      "</div>" +
      '<div class="btn-row" style="margin-top:14px">' +
        (eng.running ? '<button class="btn btn-sm" data-action="engine-stop">' + RT.t("engine.stop") + "</button>" : '<button class="btn btn-sm btn-primary" data-action="engine-start">' + RT.t("engine.start") + "</button>") +
        '<button class="btn btn-sm" data-action="engine-restart">' + RT.t("engine.restart") + "</button>" +
        '<button class="btn btn-sm" data-action="apply">' + RT.t("common.applyNow") + "</button></div></div></div>" +

      '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-zap"/></svg>' + RT.t("engine.counters") + "</div></div>" +
      '<div class="card-body"><div class="counters" style="grid-template-columns:repeat(3,minmax(0,1fr))">' +
        '<div class="counter"><div class="n">' + RT.fmtNum(eng.events) + '</div><div class="l">' + RT.t("engine.events") + "</div></div>" +
        '<div class="counter"><div class="n">' + RT.fmtNum(eng.decisions) + '</div><div class="l">' + RT.t("engine.decisions") + "</div></div>" +
        '<div class="counter ok"><div class="n">' + RT.fmtNum(eng.matched) + '</div><div class="l">' + RT.t("engine.matched") + "</div></div>" +
        '<div class="counter ok"><div class="n">' + RT.fmtNum(eng.routesAdded) + '</div><div class="l">' + RT.t("engine.routesAdded") + "</div></div>" +
        '<div class="counter err"><div class="n">' + RT.fmtNum(eng.errors) + '</div><div class="l">' + RT.t("engine.errors") + "</div></div>" +
        '<div class="counter"><div class="n">' + RT.fmtNum(eng.tcpResets) + '</div><div class="l">' + RT.t("engine.resets") + "</div></div>" +
      "</div>" +
      '<div class="spark-wrap" style="margin-top:16px"><canvas id="spark-engine"></canvas></div>' +
      '<div class="small muted">' + RT.t("dash.sparkSub") + "</div>" +
      '<details class="details" style="margin-top:14px"><summary>' + RT.t("engine.etwDiag") + "</summary><pre>" + RT.esc(eng.etwDiagnostics || "—") + "</pre></details></div></div>" +

      '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-settings"/></svg>' + RT.t("engine.settings") + "</div></div>" +
      '<div class="card-body"><form data-form="enginePolicy" class="form-section">' +
        '<div class="form-grid"><div class="field"><label>' + RT.t("engine.ttl") + '</label><input class="input" id="ep-ttl" type="number" value="' + RT.attr(cfg.engineTtlSeconds) + '"></div>' +
        '<div class="field"><label>' + RT.t("engine.maxRoutes") + '</label><input class="input" id="ep-max" type="number" value="' + RT.attr(cfg.engineMaxRoutes) + '"></div>' +
        '<div class="field"><label>' + RT.t("engine.checkInterval") + '</label><input class="input" id="ep-check" type="number" value="' + RT.attr(cfg.routeCheckInterval) + '"></div>' +
        '<div class="field"><label>' + RT.t("settings.maxIps") + '</label><input class="input" id="ep-maxips" type="number" value="' + RT.attr(cfg.maxIpsPerDomain) + '"></div></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("engine.processReconnect") + '</div><div class="d">' + RT.t("engine.processReconnectDesc") + '</div></div><button type="button" class="switch' + (cfg.processReconnect ? " on" : "") + '" data-toggle="processReconnect"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("engine.hostsSync") + '</div><div class="d">' + RT.t("engine.hostsSyncDesc") + '</div></div><button type="button" class="switch' + (cfg.enableHostsSync ? " on" : "") + '" data-toggle="enableHostsSync"></button></div>' +
        '<div class="toggle-row"><div><div class="t">' + RT.t("engine.detailed") + '</div><div class="d">' + RT.t("engine.detailedDesc") + '</div></div><button type="button" class="switch' + (cfg.enableDetailedLogging ? " on" : "") + '" data-toggle="enableDetailedLogging"></button></div>' +
        '<button class="btn btn-primary" type="submit">' + RT.t("common.save") + "</button></form></div></div></div>";

    html += '<div class="card"><div class="card-head"><div><div class="card-title"><svg class="icon"><use href="#i-log"/></svg>' + RT.t("engine.recent") + '</div><div class="card-sub">' + RT.t("engine.recentSub") + "</div></div>" +
      '<div class="filters">' + kindChips + "</div></div>" +
      '<div class="card-body tight">' + (rows ? '<div class="table-wrap" style="max-height:420px"><table class="table"><thead><tr><th>' + RT.t("engine.col.time") + "</th><th>" + RT.t("engine.col.process") + "</th><th>" + RT.t("engine.col.query") + "</th><th>" + RT.t("engine.col.kind") + "</th><th>" + RT.t("engine.col.action") + "</th></tr></thead><tbody>" + rows + "</tbody></table></div>" : empty("i-zap", RT.t("engine.noEvents"), "")) + "</div></div>";
    return html;
  };

  RT.actions["engine-filter"] = function (el) { RT.ui.engineKind = el.getAttribute("data-kind"); RT.renderPage(); };
  RT.forms.enginePolicy = function () {
    var body = {
      engineTtlSeconds: parseInt(document.getElementById("ep-ttl").value, 10) || 1800,
      engineMaxRoutes: parseInt(document.getElementById("ep-max").value, 10) || 300,
      routeCheckInterval: parseInt(document.getElementById("ep-check").value, 10) || 30,
      maxIpsPerDomain: parseInt(document.getElementById("ep-maxips").value, 10) || 32,
      processReconnect: document.querySelector('[data-toggle="processReconnect"]').classList.contains("on"),
      enableHostsSync: document.querySelector('[data-toggle="enableHostsSync"]').classList.contains("on"),
      enableDetailedLogging: document.querySelector('[data-toggle="enableDetailedLogging"]').classList.contains("on")
    };
    RT.run(RT.api("/api/config", { method: "POST", body: body }), { toast: RT.t("engine.saved"), done: function () { RT.refresh(); } });
  };

  /* =====================================================================
     ROUTES
     ===================================================================== */
  Pages.routes = function () {
    var s = RT.state;
    if (!s) return "";
    if (!RT.routesData) {
      if (!RT.routesLoading) {
        RT.routesLoading = true;
        setTimeout(function () { RT.loadRoutes(); RT.routesLoading = false; }, 0);
      }
      return '<div class="card card-body"><div class="skeleton" style="width:50%;margin-bottom:10px"></div><div class="skeleton" style="width:80%"></div></div>';
    }
    var data = RT.routesData;
    var owned = data.owned || [];
    var defaults = data.defaults || [];
    var toolbar = '<div class="toolbar">' +
      '<button class="btn" data-action="routes-refresh"><svg class="icon"><use href="#i-refresh"/></svg>' + RT.t("common.refresh") + "</button>" +
      '<button class="btn" data-action="routes-clear"><svg class="icon"><use href="#i-trash"/></svg>' + RT.t("routes.clear") + "</button>" +
      '<button class="btn" data-action="routes-restore"><svg class="icon"><use href="#i-refresh"/></svg>' + RT.t("routes.restore") + "</button>" +
      '<div class="spacer"></div>' +
      '<div class="spacer"></div></div>';

    var ownedRows = owned.map(function (r) {
      return "<tr><td class=\"mono\">" + RT.esc(r.prefix) + "</td><td class=\"mono small\">" + RT.esc(r.gateway) + "</td>" +
        '<td class="small">' + RT.esc(r.nicName || "—") + "</td><td class=\"num\">" + RT.esc(r.metric) + "</td>" +
        '<td><span class="src ' + RT.sourceClass(r.source) + '"><span class="dot"></span>' + RT.esc(RT.sourceLabel(r.source)) + '</span><div class="cell-sub">' + RT.esc(r.label || "") + "</div></td>" +
        '<td class="small muted">' + RT.fmtDur(r.ageSeconds) + '</td><td class="num">' + RT.fmtNum(r.hits) + "</td>" +
        '<td><span class="presence ' + (r.present ? "" : "missing") + '"><span class="dot"></span>' + (r.present ? RT.t("routes.present") : RT.t("routes.missing")) + "</span></td>" +
        '<td><div class="actions">' + actionBtn("i-trash", "route-delete", 'data-prefix="' + RT.attr(r.prefix) + '" data-gateway="' + RT.attr(r.gateway) + '" data-ifindex="' + r.ifIndex + '"', RT.t("common.delete"), "danger") + "</div></td></tr>";
    }).join("");
    var defaultRows = defaults.map(function (r) {
      return '<tr><td class="mono">0.0.0.0/0</td><td class="mono small">' + RT.esc(r.gateway) + "</td><td>" + RT.esc(r.nicName || "—") + '</td><td class="num">' + RT.esc(r.metric) + '</td><td class="num">' + RT.esc(r.protocol) + "</td></tr>";
    }).join("");

    var html = '<div class="grid grid-4">' +
      statCard("i-route", RT.t("routes.owned"), RT.fmtNum(owned.length), RT.t("routes.max") + " " + data.max, "") +
      statCard("i-wifi", RT.t("routes.defaults"), RT.fmtNum(defaults.length), "", "violet") +
      statCard("i-globe", RT.t("dash.hosts"), RT.fmtNum(s.hosts.entryCount), RT.t("dash.hostsEntries"), "green") +
      statCard("i-engine", RT.t("engine.mode"), RT.modeLabel(s.engine.mode), "", "amber") +
      "</div>" + toolbar;
    html += '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-route"/></svg>' + RT.t("routes.owned") +
      '<span class="badge gray">' + owned.length + "</span></div></div>" +
      (owned.length ? '<div class="table-wrap" style="max-height:calc(100vh - 380px)"><table class="table"><thead><tr><th>' + RT.t("routes.col.prefix") + "</th><th>" + RT.t("routes.col.gateway") + "</th><th>" + RT.t("routes.col.nic") + "</th><th>" + RT.t("routes.col.metric") + "</th><th>" + RT.t("routes.col.source") + "</th><th>" + RT.t("routes.col.age") + "</th><th>" + RT.t("routes.col.hits") + "</th><th>" + RT.t("routes.col.state") + "</th><th class=\"right\">" + RT.t("common.actions") + "</th></tr></thead><tbody>" + ownedRows + "</tbody></table></div>"
        : empty("i-route", RT.t("routes.empty"), RT.t("routes.emptySub"))) + "</div>";
    html += '<div class="card"><div class="card-head"><div class="card-title"><svg class="icon"><use href="#i-wifi"/></svg>' + RT.t("routes.defaults") + "</div></div>" +
      (defaults.length ? '<div class="table-wrap"><table class="table"><thead><tr><th>' + RT.t("routes.col.prefix") + "</th><th>" + RT.t("routes.col.gateway") + "</th><th>" + RT.t("routes.col.nic") + "</th><th>" + RT.t("routes.col.metric") + "</th><th>" + RT.t("routes.protocol") + "</th></tr></thead><tbody>" + defaultRows + "</tbody></table></div>" : empty("i-wifi", RT.t("routes.defaultEmpty"), "")) + "</div>";
    return html;
  };

  function statCard(icon, label, value, sub, color) {
    return '<div class="card stat-card"><div class="stat-top"><span>' + RT.esc(label) + '</span><span class="stat-icon ' + (color || "") + '"><svg class="icon"><use href="#' + icon + '"/></svg></span></div><div class="stat-value">' + value + "</div><div class=\"stat-sub\">" + RT.esc(sub || "") + "</div></div>";
  }

  RT.actions["routes-refresh"] = function () { RT.loadRoutes().then(function () { RT.toast(RT.t("toast.refreshed"), "ok"); }); };
  RT.actions["routes-clear"] = function () {
    RT.confirm({ title: RT.t("routes.clear"), message: RT.t("routes.clearConfirm"), danger: true, confirmText: RT.t("routes.clear") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/routes/clear", { method: "POST", body: {} }), { done: function (data) { RT.toast(RT.t("routes.cleared", { n: data.removed }), "ok"); RT.loadRoutes(); RT.refresh(); } });
      });
  };
  RT.actions["routes-restore"] = function () {
    RT.confirm({ title: RT.t("routes.restore"), message: RT.t("routes.restoreConfirm"), danger: true, confirmText: RT.t("routes.restore") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/system/restore-routes", { method: "POST", body: {} }), { toast: RT.t("routes.restored"), done: function () { RT.loadRoutes(); RT.refresh(); } });
      });
  };
  RT.actions["route-delete"] = function (el) {
    RT.confirm({ title: RT.t("common.delete"), message: RT.t("routes.deleteConfirm"), danger: true, confirmText: RT.t("common.delete") }).then(function (ok) {
      if (!ok) return;
      RT.run(RT.api("/api/routes/delete", { method: "POST", body: {
        prefix: el.getAttribute("data-prefix"),
        gateway: el.getAttribute("data-gateway"),
        ifIndex: parseInt(el.getAttribute("data-ifindex"), 10) || 0
      } }), { toast: RT.t("routes.deleted"), done: function () { RT.loadRoutes(); RT.refresh(); } });
    });
  };
  /* =====================================================================
     LOGS
     ===================================================================== */
  Pages.logs = function () {
    var s = RT.state;
    var levels = [["", "logs.allLevels"], ["DEBUG", "DEBUG"], ["INFO", "INFO"], ["WARN", "WARN"], ["ERROR", "ERROR"]];
    var opts = levels.map(function (l) {
      return '<option value="' + l[0] + '"' + (RT.ui.logLevel === l[0] ? " selected" : "") + ">" + RT.t(l[1]) + "</option>";
    }).join("");
    return '<div class="toolbar">' +
      '<select class="select" id="log-level" style="width:150px">' + opts + "</select>" +
      '<div class="search"><svg class="icon"><use href="#i-search"/></svg><input class="input" id="log-search" placeholder="' + RT.attr(RT.t("logs.search")) + '" value="' + RT.attr(RT.ui.logQuery || "") + '"></div>' +
      '<label class="check"><input type="checkbox" id="log-live"' + (RT.logs.live ? " checked" : "") + "><span>" + RT.t("logs.live") + "</span></label>" +
      '<label class="check"><input type="checkbox" id="log-auto"' + (RT.logs.auto ? " checked" : "") + "><span>" + RT.t("logs.autoscroll") + "</span></label>" +
      '<div class="spacer"></div>' +
      '<span class="log-stats" id="log-stats"></span>' +
      '<button class="btn btn-sm" data-action="log-export"><svg class="icon"><use href="#i-download"/></svg>' + RT.t("logs.export") + "</button>" +
      '<button class="btn btn-sm" data-action="log-archives"><svg class="icon"><use href="#i-database"/></svg>' + RT.t("logs.archives") + "</button>" +
      '<button class="btn btn-sm btn-danger" data-action="log-clear"><svg class="icon"><use href="#i-trash"/></svg>' + RT.t("logs.clear") + "</button></div>" +
      '<div class="card"><div class="log-wrap" id="log-list"></div><div class="card-body" style="padding:8px 16px;border-top:1px solid var(--line-2);display:flex;gap:12px;align-items:center"><span class="small muted">' + RT.t("logs.hint") + '</span><span class="spacer" style="flex:1"></span><span class="small muted">' + RT.t("logs.tail") + "</span></div></div>";
  };

  RT.updateLogView = function () {
    var host = document.getElementById("log-list");
    if (!host || RT.page !== "logs") return;
    var level = RT.ui.logLevel || "";
    var q = (RT.ui.logQuery || "").toLowerCase();
    var levels = { DEBUG: 0, INFO: 1, WARN: 2, ERROR: 3 };
    var entries = (RT.logs.entries || []).filter(function (e) {
      if (level && (levels[e.level] || 0) < (levels[level] || 0)) return false;
      if (q && (e.message + " " + e.category).toLowerCase().indexOf(q) < 0) return false;
      return true;
    });
    var stats = document.getElementById("log-stats");
    if (stats) stats.textContent = RT.t("logs.count", { n: entries.length });
    var scrollTop = host.scrollTop;
    if (!entries.length) { host.innerHTML = empty("i-log", RT.t("logs.empty"), ""); return; }
    host.innerHTML = entries.map(function (e) {
      return '<div class="log-line" data-line="' + RT.attr(e.time + " | " + e.level + " | " + e.category + " | " + e.message) + '">' +
        '<div class="log-time">' + RT.esc(e.time) + "</div>" +
        '<div class="lv lv-' + RT.esc(e.level) + '">' + RT.esc(e.level) + "</div>" +
        '<div class="log-cat">' + RT.esc(e.category) + "</div>" +
        '<div class="log-msg">' + RT.esc(e.message) + "</div></div>";
    }).join("");
    if (RT.logs.auto) host.scrollTop = host.scrollHeight;
    else host.scrollTop = scrollTop;
  };

  document.addEventListener("change", function (e) {
    if (!e.target) return;
    if (e.target.id === "log-level") { RT.ui.logLevel = e.target.value; RT.updateLogView(); }
    if (e.target.id === "log-live") { RT.logs.live = e.target.checked; if (RT.logs.live) RT.loadLogs(false); }
    if (e.target.id === "log-auto") { RT.logs.auto = e.target.checked; if (RT.logs.auto) { var h = document.getElementById("log-list"); if (h) h.scrollTop = h.scrollHeight; } }
  });

  document.addEventListener("dblclick", function (e) {
    var line = e.target.closest(".log-line");
    if (!line) return;
    RT.copy(line.getAttribute("data-line") || line.textContent);
    RT.toast(RT.t("logs.copied"), "ok");
  });

  RT.actions["log-archives"] = function () {
    RT.openModal({
      size: "lg",
      title: RT.t("logs.archivesTitle"),
      body: '<div class="small muted" style="margin-bottom:10px;line-height:1.6">' + RT.t("logs.archivesHint") + '</div>' +
        '<select class="select" id="log-archive-select" style="width:100%;margin-bottom:10px"></select>' +
        '<pre id="log-archive-pre" style="max-height:55vh;overflow:auto;white-space:pre-wrap;font-family:var(--mono);font-size:12px;line-height:1.6;margin:0;padding:12px;background:var(--bg-2);border:1px solid var(--line-2);border-radius:8px">' + RT.t("logs.archivesLoading") + "</pre>",
      onOpen: function () {
        var sel = document.getElementById("log-archive-select");
        var pre = document.getElementById("log-archive-pre");
        function show(name) {
          RT.run(RT.api("/api/logs/archive?name=" + encodeURIComponent(name)), {
            done: function (data) {
              pre.textContent = data.text || "";
              pre.scrollTop = pre.scrollHeight;
            },
            toast: null
          });
        }
        RT.run(RT.api("/api/logs/archives"), {
          done: function (data) {
            var files = (data && data.files) || [];
            if (!files.length) {
              sel.innerHTML = '<option>' + RT.t("logs.archivesEmpty") + "</option>";
              pre.textContent = RT.t("logs.archivesEmpty");
              return;
            }
            sel.innerHTML = files.map(function (f) {
              return '<option value="' + RT.attr(f.name) + '">' + RT.esc(f.name) + " · " + RT.fmtNum(f.size) + " B · " + RT.esc(f.time) + "</option>";
            }).join("");
            sel.addEventListener("change", function () { show(sel.value); });
            show(files[0].name);
          },
          toast: null
        });
      }
    });
  };

  RT.actions["log-clear"] = function () {
    RT.openModal({
      size: "sm",
      title: RT.t("logs.clearTitle"),
      body: '<div class="stack">' +
        '<button class="btn" data-clear-mode="ring" style="justify-content:flex-start">' + RT.t("logs.clearRing") + "</button>" +
        '<button class="btn" data-clear-mode="file" style="justify-content:flex-start">' + RT.t("logs.clearFile") + "</button>" +
        '<button class="btn btn-danger" data-clear-mode="both" style="justify-content:flex-start">' + RT.t("logs.clearBoth") + "</button></div>",
      onOpen: function () {
        document.querySelectorAll("[data-clear-mode]").forEach(function (b) {
          b.addEventListener("click", function () {
            var mode = b.getAttribute("data-clear-mode");
            RT.run(RT.api("/api/logs/clear", { method: "POST", body: { mode: mode } }), {
              done: function () {
                if (mode === "ring" || mode === "both") RT.logs.entries = [];
                RT.logs.after = 0;
                RT.closeModal();
                RT.toast(RT.t("logs.cleared"), "ok");
                RT.loadLogs(false);
              }
            });
          });
        });
      }
    });
  };

  RT.actions["log-export"] = function () {
    var body = JSON.stringify({ level: RT.ui.logLevel || "", q: RT.ui.logQuery || "" });
    fetch("/api/logs/export", { method: "POST", headers: { "X-RT-Token": RT.boot.token, "Content-Type": "application/json" }, body: body })
      .then(function (r) { return r.blob(); })
      .then(function (blob) {
        var a = document.createElement("a");
        a.href = URL.createObjectURL(blob);
        a.download = "RouteSplit-log-" + new Date().toISOString().replace(/[:T]/g, "-").substring(0, 19) + ".txt";
        document.body.appendChild(a); a.click(); setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 500);
        RT.toast(RT.t("logs.exported"), "ok");
      }).catch(function () { RT.toast(RT.t("toast.failed"), "err"); });
  };

  /* =====================================================================
     SHARED ADMIN ACTIONS (backup restore, migrate, factory)
     ===================================================================== */
  RT.actions["restore-backup"] = function (el) {
    var name = el.getAttribute("data-name");
    RT.confirm({ title: RT.t("settings.restoreBackup"), message: RT.t("settings.restoreConfirm", { name: name }), danger: true, confirmText: RT.t("settings.restoreBackup") })
      .then(function (ok) {
        if (!ok) return;
        RT.run(RT.api("/api/system/restore-backup", { method: "POST", body: { name: name } }), { toast: RT.t("settings.restored"), done: function () { RT.refresh(); } });
      });
  };

  RT.actions["factory-reset"] = function () {
    RT.openModal({
      size: "sm",
      title: RT.t("settings.factory"),
      body: '<div class="banner banner-err" style="margin-bottom:14px"><svg class="icon"><use href="#i-alert"/></svg><div>' + RT.t("settings.factoryHint") + "</div></div>" +
        '<div class="field"><label>' + RT.t("settings.factoryPrompt") + '</label><input class="input mono" id="factory-input" placeholder="RESET"></div>',
      footer: '<div class="spacer"></div><button class="btn" data-action="modal-close">' + RT.t("common.cancel") + "</button>" +
        '<button class="btn btn-danger" id="factory-run" disabled>' + RT.t("settings.factoryBtn") + "</button>",
      onOpen: function () {
        var input = document.getElementById("factory-input");
        var btn = document.getElementById("factory-run");
        input.addEventListener("input", function () { btn.disabled = input.value.trim().toUpperCase() !== "RESET"; });
        btn.addEventListener("click", function () {
          btn.disabled = true;
          RT.run(RT.api("/api/system/factory-reset", { method: "POST", body: { confirm: "RESET" } }), {
            done: function () { RT.closeModal(); RT.toast(RT.t("settings.factoryDone"), "ok"); RT.refresh(); },
            failed: function () { btn.disabled = false; }
          });
        });
      }
    });
  };

  /* route loader guard for repeated page renders */
  var originalLoadRoutes = RT.loadRoutes;
  RT.loadRoutes = function () {
    RT.routesLoading = true;
    return originalLoadRoutes().then(function (v) { RT.routesLoading = false; return v; }, function (e) { RT.routesLoading = false; throw e; });
  };
})();
