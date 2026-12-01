export function mountDeliverySettings({parent,add,button,view,changed}) {
    const details=add(parent,"details","","private-delivery-settings");
    details.hidden=true;
    add(details,"summary","投递设置");
    add(details,"p","同一账号三端同步。双方设备核对不变；符合双方设置时自动加密离线投递，否则留在发送设备。平台不能解密托管内容。");
    const sendLabel=add(details,"label",""),send=add(sendLabel,"input","");send.type="checkbox";send.name="allowSendMailbox";
    add(sendLabel,"span","允许我新发的消息加密离线托管");
    const receiveLabel=add(details,"label",""),receive=add(receiveLabel,"input","");receive.type="checkbox";receive.name="allowReceiveMailbox";
    add(receiveLabel,"span","我不在线时允许加密留言（关闭为仅在线私聊）");
    add(details,"small","两项默认关闭，保存后发送不再逐条询问。仅托管密文，最长7天；接收设备确认完整保存后清理。原有本机待发消息不会因开启设置而自动上传。已受理投递按原期限继续，设置不影响业务通知或见证。");
    const notice=add(details,"p","","private-delivery-notice");notice.setAttribute("role","status");
    let policy,editing=false,saving=false,editRevision;
    const save=button(details,"保存投递设置",async()=>{
        if(!policy||saving)return;saving=true;save.disabled=true;
        try {
            await view().saveDelivery({allowSend:send.checked,allowReceive:receive.checked,revision:editRevision??policy.own.revision,consentVersion:1});
            editing=false;editRevision=undefined;notice.textContent="已保存，之后新发送的消息按设置自动投递。";
        }finally{saving=false;changed();}
    });
    const edit=()=>{if(!editing)editRevision=policy?.own?.revision;editing=true;notice.textContent="尚未保存。";};send.onchange=receive.onchange=edit;
    return next=>{
        policy=next.delivery;
        details.hidden=!next.ready||!policy;
        if(policy&&!editing&&!saving){send.checked=policy.own.allowSend;receive.checked=policy.own.allowReceive;}
        save.disabled=saving||!next.ready||!policy;
    };
}
