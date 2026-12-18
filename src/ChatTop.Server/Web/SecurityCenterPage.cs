namespace ChatTop.Server.Web;

/// <summary>
/// 纯网页安全中心：挂在同一个服务下，浏览器直接打开即可用。
/// 客户端「账号安全」按钮只是用默认浏览器打开这个网址。
/// </summary>
public static class SecurityCenterPage
{
    public const string Html = """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>chattop 安全中心</title>
<style>
  *{box-sizing:border-box}
  body{margin:0;background:#eef4fa;color:#2b333b;font-family:-apple-system,"Segoe UI","Microsoft YaHei",sans-serif;line-height:1.6}
  header{background:linear-gradient(135deg,#1E9FFF,#3F7BFF);color:#fff;padding:26px 20px}
  .wrap{max-width:880px;margin:0 auto;padding:0 20px}
  header h1{margin:0;font-size:20px;font-weight:600}
  header p{margin:6px 0 0;opacity:.85;font-size:13px}
  .tabs{display:flex;gap:8px;margin:22px 0 14px;flex-wrap:wrap}
  .tabs button{border:1px solid #cfe0f2;background:#fff;color:#456;padding:9px 16px;border-radius:20px;cursor:pointer;font-size:14px}
  .tabs button.active{background:#1E9FFF;border-color:#1E9FFF;color:#fff;box-shadow:0 6px 16px rgba(30,159,255,.3)}
  .card{background:#fff;border-radius:14px;padding:22px 24px;box-shadow:0 10px 28px rgba(24,64,112,.07);margin-bottom:16px}
  .card h2{margin:0 0 4px;font-size:16px}
  .card .hint{color:#8d9aa8;font-size:12.5px;margin:0 0 16px}
  label{display:block;font-size:13px;color:#5b6876;margin:12px 0 6px}
  input,textarea{width:100%;padding:10px 12px;border:1px solid #d8e4f0;border-radius:9px;font-size:14px;outline:none;background:#fbfdff;font-family:inherit}
  input:focus,textarea:focus{border-color:#1E9FFF;background:#fff}
  .row{display:flex;gap:10px;flex-wrap:wrap}
  .row>*{flex:1 1 220px}
  button.primary{background:#1E9FFF;color:#fff;border:none;padding:11px 20px;border-radius:9px;font-size:14px;cursor:pointer;margin-top:16px}
  button.primary:hover{background:#0f8ce8}
  button.ghost{background:#fff;border:1px solid #cfe0f2;color:#456;padding:10px 18px;border-radius:9px;cursor:pointer;margin:8px 8px 0 0;font-size:13.5px}
  button.danger{background:#e5484d;border:none;color:#fff;padding:10px 18px;border-radius:9px;cursor:pointer;margin:8px 8px 0 0;font-size:13.5px}
  .msg{margin-top:14px;font-size:13.5px;padding:10px 14px;border-radius:9px;display:none}
  .msg.ok{display:block;background:#e9f8f0;color:#1a7f4b}
  .msg.err{display:block;background:#fdecec;color:#b42318}
  .kv{display:flex;justify-content:space-between;padding:9px 0;border-bottom:1px dashed #e8eef5;font-size:13.5px}
  .kv:last-child{border-bottom:none}
  .kv span:first-child{color:#7a8794}
  table{width:100%;border-collapse:collapse;font-size:13px;margin-top:8px}
  th,td{text-align:left;padding:8px 6px;border-bottom:1px solid #eef3f9}
  th{color:#8d9aa8;font-weight:500}
  .badge{display:inline-block;padding:1px 8px;border-radius:10px;font-size:11.5px;background:#e9f8f0;color:#1a7f4b}
  .badge.warn{background:#fff3e6;color:#b25e00}
  .badge.err{background:#fdecec;color:#b42318}
  .hidden{display:none}
  footer{text-align:center;color:#96a3b1;font-size:12px;padding:26px 0 40px}
  a{color:#1E9FFF}
</style>
</head>
<body>
<header><div class="wrap">
  <h1>chattop 安全中心</h1>
  <p>不用装客户端、不用登录 chattop，浏览器直接打开就能用。冻结立即生效，冻结不会自动解除。</p>
</div></header>

<div class="wrap">
  <div class="tabs">
    <button class="active" data-tab="sos">紧急冻结</button>
    <button data-tab="me">本人区</button>
    <button data-tab="unfreeze">解冻账号</button>
  </div>

  <!-- 紧急冻结 -->
  <section id="tab-sos">
    <div class="card">
      <h2>紧急冻结</h2>
      <p class="hint">自己号被盗、或好友号被盗，填账号就能立即冻结，盗号者会被踢下线。冻结不需要登录、不需要验证码。</p>
      <div class="row">
        <div><label>账号（userId）</label><input id="sos-uid" placeholder="例如 alice"></div>
        <div><label>理由（可选）</label><input id="sos-reason" placeholder="例如 账号疑似被盗"></div>
      </div>
      <button class="primary" onclick="sos()">立即冻结</button>
      <div class="msg" id="sos-msg"></div>
    </div>
  </section>

  <!-- 本人区 -->
  <section id="tab-me" class="hidden">
    <div class="card" id="me-login">
      <h2>进入本人区</h2>
      <p class="hint">用账号 + 注册邮箱 + 邮箱验证码进入。验证码会发到你的注册邮箱。</p>
      <div class="row">
        <div><label>账号（userId）</label><input id="me-uid" placeholder="例如 alice"></div>
        <div><label>注册邮箱</label><input id="me-email" placeholder="you@outlook.com"></div>
      </div>
      <button class="primary" onclick="meSend()">发送验证码</button>
      <div id="me-code-box" class="hidden">
        <div class="row"><div><label>邮箱验证码</label><input id="me-code" placeholder="6 位数字"></div></div>
        <button class="primary" onclick="meLogin()">验证并进入</button>
      </div>
      <div class="msg" id="me-msg"></div>
    </div>

    <div id="me-panel" class="hidden">
      <div class="card">
        <h2>账号概况</h2>
        <div id="me-info"></div>
      </div>

      <div class="card">
        <h2>登录设备</h2>
        <p class="hint">发现陌生设备？先改密码，再点「踢所有设备下线」。</p>
        <div id="me-devices"></div>
        <button class="ghost" onclick="kickAll()">踢所有设备下线</button>
      </div>

      <div class="card">
        <h2>改密码</h2>
        <div class="row">
          <div><label>新密码（至少 8 位）</label><input id="me-newpwd" type="password"></div>
          <div><label>再输一次</label><input id="me-newpwd2" type="password"></div>
        </div>
        <button class="primary" onclick="changePwd()">修改密码</button>
        <div class="msg" id="me-pwd-msg"></div>
      </div>

      <div class="card">
        <h2>更换绑定邮箱</h2>
        <p class="hint">需要新邮箱验证码 + 一枚一次性恢复码。恢复码是注册时下发的那一组，不保存在邮箱里。</p>
        <div class="row">
          <div><label>新邮箱</label><input id="me-newmail" placeholder="new@outlook.com"></div>
        </div>
        <button class="ghost" onclick="sendRebind()">发送验证码到新邮箱</button>
        <div class="row">
          <div><label>新邮箱验证码</label><input id="me-newmailcode"></div>
          <div><label>一次性恢复码</label><input id="me-recovery" placeholder="例如 A1B2-C3D4"></div>
        </div>
        <button class="primary" onclick="rebind()">确认更换</button>
        <div class="msg" id="me-mail-msg"></div>
      </div>

      <div class="card">
        <h2>近期安全事件</h2>
        <div id="me-events"></div>
      </div>

      <div class="card">
        <h2>危险操作</h2>
        <p class="hint">冻结后所有设备立即下线；注销是软删除，账号名保留占位，本地聊天记录不受影响。</p>
        <button class="ghost" onclick="freezeMe()">冻结账号</button>
        <button class="danger" onclick="deleteMe()">注销账号</button>
        <div class="msg" id="me-danger-msg"></div>
      </div>
    </div>
  </section>

  <!-- 解冻 -->
  <section id="tab-unfreeze" class="hidden">
    <div class="card">
      <h2>解冻账号</h2>
      <p class="hint">解冻需要两样东西：邮箱验证码 + 注册时下发的一次性恢复码，并且必须设置新密码。冻结容易、解冻难，就是为了让盗号的拿不走你的号。</p>
      <div class="row">
        <div><label>账号（userId）</label><input id="uf-uid" placeholder="例如 alice"></div>
        <div><label>注册邮箱</label><input id="uf-email"></div>
      </div>
      <button class="primary" onclick="ufSend()">发送验证码</button>
      <div id="uf-box" class="hidden">
        <div class="row">
          <div><label>邮箱验证码</label><input id="uf-code"></div>
          <div><label>一次性恢复码</label><input id="uf-recovery" placeholder="例如 A1B2-C3D4"></div>
        </div>
        <div class="row"><div><label>新密码（至少 8 位）</label><input id="uf-newpwd" type="password"></div></div>
        <button class="primary" onclick="ufVerify()">解冻并设置新密码</button>
      </div>
      <div class="msg" id="uf-msg"></div>
    </div>
  </section>

  <footer>chattop · 账号表在云端，聊天记录只在你电脑上</footer>
</div>

<script>
let secToken = "";
let rebindTicket = "";

function $(id){return document.getElementById(id)}
function show(id,text,ok){const el=$(id);el.className="msg "+(ok?"ok":"err");el.textContent=text}
function hide(id){$(id).className="msg"}

async function api(path, body){
  const opt = body === undefined ? {method:"GET"} : {
    method:"POST", headers:{"Content-Type":"application/json"}, body:JSON.stringify(body)
  };
  const resp = await fetch(path, opt);
  return await resp.json();
}

document.querySelectorAll(".tabs button").forEach(btn=>{
  btn.onclick = ()=>{
    document.querySelectorAll(".tabs button").forEach(b=>b.classList.remove("active"));
    btn.classList.add("active");
    ["sos","me","unfreeze"].forEach(t=>{
      $("tab-"+t).classList.toggle("hidden", t !== btn.dataset.tab);
    });
  };
});

async function sos(){
  hide("sos-msg");
  const uid = $("sos-uid").value.trim();
  if(!uid){ show("sos-msg","请填写账号",false); return; }
  const r = await api("/api/security/freeze", {userId:uid, reason:$("sos-reason").value.trim()});
  show("sos-msg", r.message || (r.ok?"已处理":"操作失败"), r.ok);
}

async function meSend(){
  hide("me-msg");
  const uid = $("me-uid").value.trim(), email = $("me-email").value.trim();
  if(!uid || !email){ show("me-msg","账号和邮箱都要填",false); return; }
  const r = await api("/api/security/me/start", {userId:uid, email:email});
  if(r.ok){
    window.__ticketId = r.ticketId;
    $("me-code-box").classList.remove("hidden");
    show("me-msg","验证码已发送到 "+(r.maskedEmail||email),true);
  }
  else show("me-msg", r.message, false);
}

async function meLogin(){
  hide("me-msg");
  const r = await api("/api/security/me/login", {ticketId: window.__ticketId, code: $("me-code").value.trim()});
  if(!r.ok){ show("me-msg", r.message, false); return; }
  secToken = r.secToken;
  $("me-login").classList.add("hidden");
  $("me-panel").classList.remove("hidden");
  await loadOverview();
}

async function loadOverview(){
  const r = await api("/api/security/me/overview?secToken="+encodeURIComponent(secToken));
  if(!r.ok){ show("me-msg", r.message, false); return; }
  const a = r.account || {};
  $("me-info").innerHTML =
    kv("账号", a.userId) + kv("昵称", a.nickname) + kv("邮箱", a.email) +
    kv("状态", a.status === "active" ? "<span class='badge'>正常</span>" :
              a.status === "frozen" ? "<span class='badge err'>已冻结</span>" :
              a.status === "deleted" ? "<span class='badge err'>已注销</span>" : a.status) +
    kv("当前在线", a.online ? "<span class='badge'>在线</span>" : "离线");

  const devices = r.devices || [];
  $("me-devices").innerHTML = devices.length === 0 ? "<p class='hint'>暂无记录</p>" :
    "<table><tr><th>设备</th><th>最后登录</th><th>IP</th></tr>" +
    devices.map(d=>"<tr><td>"+esc(d.name||d.deviceId)+"</td><td>"+time(d.lastLogin)+"</td><td>"+esc(d.lastIp||"")+"</td></tr>").join("") +
    "</table>";

  const events = r.events || [];
  $("me-events").innerHTML = events.length === 0 ? "<p class='hint'>暂无记录</p>" :
    "<table><tr><th>时间</th><th>事件</th><th>说明</th></tr>" +
    events.map(e=>"<tr><td>"+time(e.createdAt)+"</td><td>"+esc(e.kind)+"</td><td>"+esc(e.detail)+"</td></tr>").join("") +
    "</table>";
}

function kv(k,v){return "<div class='kv'><span>"+k+"</span><span>"+(v||"")+"</span></div>"}
function esc(s){return String(s==null?"":s).replace(/[&<>"]/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;","\"":"&quot;"}[c]))}
function time(ms){ if(!ms) return "-"; const d=new Date(ms); return d.toLocaleString(); }

async function act(action, extra){
  return await api("/api/security/me/action", Object.assign({secToken:secToken, action:action}, extra||{}));
}

async function kickAll(){
  const r = await act("kickAll");
  show("me-danger-msg", r.message, r.ok);
  if(r.ok) await loadOverview();
}

async function changePwd(){
  const p1 = $("me-newpwd").value, p2 = $("me-newpwd2").value;
  if(p1 !== p2){ show("me-pwd-msg","两次输入的密码不一致",false); return; }
  const r = await act("changePassword", {newPassword:p1});
  show("me-pwd-msg", r.message, r.ok);
}

async function sendRebind(){
  const mail = $("me-newmail").value.trim();
  const r = await api("/api/security/me/sendcode", {secToken:secToken, newEmail:mail});
  if(r.ok){ rebindTicket = r.ticketId; show("me-mail-msg","验证码已发送到新邮箱",true); }
  else show("me-mail-msg", r.message, false);
}

async function rebind(){
  const r = await act("rebindEmail", {
    newEmail: $("me-newmail").value.trim(),
    ticketId: rebindTicket,
    newEmailCode: $("me-newmailcode").value.trim(),
    recoveryCode: $("me-recovery").value.trim()
  });
  show("me-mail-msg", r.message, r.ok);
}

async function freezeMe(){
  const r = await act("freeze");
  show("me-danger-msg", r.message, r.ok);
}

async function deleteMe(){
  if(!confirm("确定注销账号？注销后账号名保留占位，本地聊天记录不受影响。")) return;
  const r = await act("delete");
  show("me-danger-msg", r.message, r.ok);
}

async function ufSend(){
  hide("uf-msg");
  const r = await api("/api/security/unfreeze/start", {userId:$("uf-uid").value.trim(), email:$("uf-email").value.trim()});
  if(r.ok){ window.__ufTicket = r.ticketId; $("uf-box").classList.remove("hidden"); show("uf-msg","验证码已发送",true); }
  else show("uf-msg", r.message, false);
}

async function ufVerify(){
  const r = await api("/api/security/unfreeze/verify", {
    ticketId: window.__ufTicket,
    code: $("uf-code").value.trim(),
    recoveryCode: $("uf-recovery").value.trim(),
    newPassword: $("uf-newpwd").value
  });
  show("uf-msg", r.message, r.ok);
}

// 记录票据
</script>
</body>
</html>
""";
}
