namespace ChatTop.Server.Web;

/// <summary>安全中心静态页：紧急冻结 / 本人区 / 解冻。前端手写原生 JS，无框架。</summary>
public static class SecurityCenterPage
{
    public static string Html => """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>chattop 安全中心</title>
<style>
*{box-sizing:border-box}body{margin:0;font-family:"Microsoft YaHei","PingFang SC",system-ui,sans-serif;background:#F4F8FC;color:#22313F}
.wrap{max-width:520px;margin:0 auto;padding:24px 18px 60px}
.logo{display:flex;align-items:center;gap:10px;margin-bottom:18px}
.dot{width:30px;height:30px;border-radius:9px;background:#1E9FFF;color:#fff;display:flex;align-items:center;justify-content:center;font-weight:700}
h1{font-size:18px;margin:0}
.tabs{display:flex;background:#fff;border:1px solid #E4EDF6;border-radius:10px;overflow:hidden;margin-bottom:16px}
.tabs button{flex:1;padding:11px 0;border:0;background:#fff;font-size:14px;color:#5A6B7B;cursor:pointer}
.tabs button.on{background:#1E9FFF;color:#fff;font-weight:600}
.card{background:#fff;border:1px solid #E4EDF6;border-radius:12px;padding:18px;margin-bottom:14px}
.card h2{font-size:15px;margin:0 0 6px}
p.tip{font-size:12.5px;color:#7A8A99;line-height:1.7;margin:0 0 14px}
label{display:block;font-size:12.5px;color:#5A6B7B;margin:10px 0 6px}
input{width:100%;padding:10px 12px;border:1px solid #DDE8F2;border-radius:8px;font-size:14px;outline:none;background:#FBFDFF}
input:focus{border-color:#1E9FFF}
.btn{width:100%;margin-top:14px;padding:11px;border:0;border-radius:8px;background:#1E9FFF;color:#fff;font-size:14px;font-weight:600;cursor:pointer}
.btn.ghost{background:#fff;color:#1E9FFF;border:1px solid #1E9FFF}
.btn.danger{background:#FF5A5A}
.btn:disabled{opacity:.55;cursor:default}
.msg{font-size:13px;margin-top:12px;line-height:1.6;min-height:18px;color:#1E9FFF}
.msg.err{color:#FF5A5A}.msg.ok{color:#3CC77C}
.row{display:flex;justify-content:space-between;font-size:13px;padding:8px 0;border-bottom:1px dashed #EEF4FA;gap:12px}
.row:last-child{border-bottom:0}.row span:first-child{color:#7A8A99;flex:none}.row span:last-child{text-align:right;word-break:break-all}
.hidden{display:none}
.badge{display:inline-block;padding:2px 8px;border-radius:20px;font-size:12px}
.badge.ok{background:#E8F8EF;color:#2AA463}.badge.bad{background:#FFECEC;color:#E5484D}
</style>
</head>
<body>
<div class="wrap">
  <div class="logo"><div class="dot">C</div><h1>chattop 安全中心</h1></div>
  <div class="tabs">
    <button id="tabFreeze" class="on" onclick="show('freeze')">紧急冻结</button>
    <button id="tabMe" onclick="show('me')">本人区</button>
    <button id="tabUnfreeze" onclick="show('unfreeze')">解冻</button>
  </div>

  <div id="paneFreeze" class="card">
    <h2>一键冻结账号</h2>
    <p class="tip">感觉验证码被骗走了？先冻上再说。冻结后所有设备立即掉线、无法登录；冻结不会自动解除，要解冻必须同时有“邮箱验证码 + 恢复码 + 新密码”。</p>
    <label>注册邮箱</label>
    <input id="fzEmail" placeholder="you@outlook.com" autocomplete="off">
    <button class="btn danger" id="fzBtn" onclick="freeze()">立即冻结</button>
    <div class="msg" id="fzMsg"></div>
  </div>

  <div id="paneMe" class="hidden">
    <div class="card" id="meLogin">
      <h2>进入本人区</h2>
      <p class="tip">先用邮箱验证码证明你是本人，之后才能看设备列表和操作账号。</p>
      <label>注册邮箱</label>
      <input id="meEmail" placeholder="you@outlook.com" autocomplete="off">
      <button class="btn" id="meSendBtn" onclick="meSend()">发送验证码</button>
      <div class="hidden" id="meCodeBox">
        <label>邮件里的 6 位验证码</label>
        <input id="meCode" maxlength="6" inputmode="numeric">
        <button class="btn" id="meLoginBtn" onclick="meLogin()">进入</button>
      </div>
      <div class="msg" id="meMsg"></div>
    </div>

    <div class="hidden" id="mePanel">
      <div class="card"><h2>账号概览</h2><div id="meOverview"></div></div>
      <div class="card"><h2>最近登录设备</h2><div id="meDevices"></div></div>
      <div class="card"><h2>最近安全事件</h2><div id="meEvents"></div></div>
      <div class="card">
        <h2>高危操作（需再收一次验证码）</h2>
        <label>邮箱验证码</label>
        <input id="opCode" maxlength="6" inputmode="numeric" placeholder="点下面按钮获取">
        <button class="btn ghost" id="opSendBtn" onclick="opSend()">发验证码</button>
        <label>新密码（仅改密时需要）</label>
        <input id="opPassword" type="password" placeholder="至少 6 位">
        <button class="btn" id="opPwdBtn" onclick="op('changePassword')">修改密码</button>
        <button class="btn ghost" id="opOutBtn" onclick="op('logoutAll')">下线所有设备</button>
        <button class="btn danger" id="opFzBtn" onclick="op('freeze')">冻结账号</button>
        <div class="msg" id="opMsg"></div>
      </div>
    </div>
  </div>

  <div id="paneUnfreeze" class="hidden">
    <div class="card">
      <h2>解冻账号</h2>
      <p class="tip">三样东西缺一不可：邮箱验证码、当初抄下的恢复码（形如 A1B2-C3D4）、一个你现在想用的新密码。恢复码用一枚少一枚。</p>
      <label>注册邮箱</label>
      <input id="ufEmail" placeholder="you@outlook.com" autocomplete="off">
      <button class="btn" id="ufSendBtn" onclick="ufSend()">发送验证码</button>
      <label>邮件验证码</label>
      <input id="ufCode" maxlength="6" inputmode="numeric">
      <label>恢复码</label>
      <input id="ufRecovery" placeholder="A1B2-C3D4" autocomplete="off">
      <label>新密码</label>
      <input id="ufPassword" type="password" placeholder="至少 6 位">
      <button class="btn" id="ufBtn" onclick="unfreeze()">解冻并改密</button>
      <div class="msg" id="ufMsg"></div>
    </div>
  </div>
</div>

<script>
var state = { meTicket: '', ufTicket: '', opTicket: '', secToken: '' };
function el(id) { return document.getElementById(id); }
function say(id, text, kind) {
  var box = el(id);
  box.className = 'msg' + (kind ? ' ' + kind : '');
  box.textContent = text;
}
function show(name) {
  el('paneFreeze').className = name === 'freeze' ? 'card' : 'hidden';
  el('paneMe').className = name === 'me' ? '' : 'hidden';
  el('paneUnfreeze').className = name === 'unfreeze' ? '' : 'hidden';
  el('tabFreeze').className = name === 'freeze' ? 'on' : '';
  el('tabMe').className = name === 'me' ? 'on' : '';
  el('tabUnfreeze').className = name === 'unfreeze' ? 'on' : '';
}
function post(url, body) {
  return fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body || {})
  }).then(function (r) { return r.json().catch(function () { return {}; }); });
}
function get(url, token) {
  return fetch(url, { headers: token ? { 'Authorization': 'Bearer ' + token } : {} })
    .then(function (r) { return r.json().catch(function () { return {}; }); });
}

function freeze() {
  var email = el('fzEmail').value.trim();
  if (!email) { say('fzMsg', '先填邮箱', 'err'); return; }
  el('fzBtn').disabled = true;
  post('/api/security/freeze', { email: email }).then(function (r) {
    el('fzBtn').disabled = false;
    if (r.ok) say('fzMsg', '已冻结。所有设备立即掉线，请到“解冻”页恢复。', 'ok');
    else say('fzMsg', r.error || '操作失败', 'err');
  }).catch(function () { el('fzBtn').disabled = false; say('fzMsg', '网络异常', 'err'); });
}

function meSend() {
  var email = el('meEmail').value.trim();
  if (!email) { say('meMsg', '先填邮箱', 'err'); return; }
  el('meSendBtn').disabled = true;
  post('/api/security/me/start', { email: email }).then(function (r) {
    el('meSendBtn').disabled = false;
    if (!r.ok) { say('meMsg', r.error || '发送失败', 'err'); return; }
    state.meTicket = r.ticketId;
    el('meCodeBox').className = '';
    say('meMsg', '验证码已发到邮箱，' + (r.minutes || 10) + ' 分钟内有效', 'ok');
  }).catch(function () { el('meSendBtn').disabled = false; say('meMsg', '网络异常', 'err'); });
}

function meLogin() {
  var code = el('meCode').value.trim();
  if (!state.meTicket) { say('meMsg', '先点“发送验证码”', 'err'); return; }
  if (!code) { say('meMsg', '填验证码', 'err'); return; }
  el('meLoginBtn').disabled = true;
  post('/api/security/me/login', { ticketId: state.meTicket, code: code }).then(function (r) {
    el('meLoginBtn').disabled = false;
    if (!r.ok) { say('meMsg', r.error || '验证码不对', 'err'); return; }
    state.secToken = r.token;
    el('meLogin').className = 'hidden';
    el('mePanel').className = '';
    loadOverview();
  }).catch(function () { el('meLoginBtn').disabled = false; say('meMsg', '网络异常', 'err'); });
}

function loadOverview() {
  get('/api/security/me/overview', state.secToken).then(function (r) {
    if (!r.ok) { say('meMsg', '登录已过期，请刷新页面重新进入', 'err'); return; }
    el('meOverview').innerHTML = row('昵称', esc(r.nickname)) + row('邮箱', esc(r.maskedEmail)) +
      row('状态', r.status === 'frozen' ? '<span class="badge bad">已冻结</span>' : '<span class="badge ok">正常</span>') +
      row('剩余恢复码', r.remainingCodes + ' 枚');

    var dv = '';
    (r.devices || []).forEach(function (d) {
      dv += row(d.deviceName || '未命名设备', esc(stamp(d.lastSeen) + (d.ip ? ' · ' + d.ip : '')));
    });
    el('meDevices').innerHTML = dv || '<p class="tip">还没有记录</p>';

    var ev = '';
    (r.events || []).forEach(function (e) {
      ev += row(esc(stamp(e.at) + (e.ip ? ' · ' + e.ip : '')), esc(e.text || e.kind));
    });
    el('meEvents').innerHTML = ev || '<p class="tip">还没有记录</p>';
  });
}

function row(k, v) { return '<div class="row"><span>' + k + '</span><span>' + v + '</span></div>'; }
function esc(s) {
  return String(s == null ? '' : s).replace(/[&<>]/g, function (c) {
    return { '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c];
  });
}
function stamp(ms) {
  if (!ms) return '-';
  var d = new Date(ms);
  function p(n) { return n < 10 ? '0' + n : '' + n; }
  return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes());
}

function opSend() {
  post('/api/security/me/sendcode', {}).then(function (r) {
    if (r.ok) { state.opTicket = r.ticketId; say('opMsg', '验证码已发送', 'ok'); }
    else say('opMsg', '发送失败', 'err');
  }).catch(function () { say('opMsg', '网络异常', 'err'); });
}

function op(action) {
  var code = el('opCode').value.trim();
  if (!state.opTicket) { say('opMsg', '先点“发验证码”', 'err'); return; }
  if (!code) { say('opMsg', '先填验证码', 'err'); return; }
  post('/api/security/me/action', {
    ticketId: state.opTicket,
    code: code,
    action: action,
    newPassword: el('opPassword').value
  }).then(function (r) {
    if (r.ok) { say('opMsg', r.message || '完成', 'ok'); loadOverview(); }
    else say('opMsg', r.error || '失败', 'err');
  }).catch(function () { say('opMsg', '网络异常', 'err'); });
}

function ufSend() {
  var email = el('ufEmail').value.trim();
  if (!email) { say('ufMsg', '先填邮箱', 'err'); return; }
  post('/api/security/unfreeze/start', { email: email }).then(function (r) {
    if (r.ok) { state.ufTicket = r.ticketId; say('ufMsg', '验证码已发送', 'ok'); }
    else say('ufMsg', r.error || '发送失败', 'err');
  }).catch(function () { say('ufMsg', '网络异常', 'err'); });
}

function unfreeze() {
  if (!state.ufTicket) { say('ufMsg', '先点“发送验证码”', 'err'); return; }
  post('/api/security/unfreeze/verify', {
    ticketId: state.ufTicket,
    code: el('ufCode').value.trim(),
    recoveryCode: el('ufRecovery').value.trim(),
    password: el('ufPassword').value
  }).then(function (r) {
    if (r.ok) say('ufMsg', '已解冻，还剩 ' + r.remainingCodes + ' 枚恢复码。请用新密码登录客户端。', 'ok');
    else say('ufMsg', r.error || '解冻失败', 'err');
  }).catch(function () { say('ufMsg', '网络异常', 'err'); });
}
</script>
</body>
</html>
""";
}
