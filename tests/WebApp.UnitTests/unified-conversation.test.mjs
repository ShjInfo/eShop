import test from 'node:test';
import assert from 'node:assert/strict';
import {conversationEntries} from '../../src/WebApp/wwwroot/private-chat/conversation-order.mjs';

test('letters and encrypted messages share chronological display without mutating local queue',()=>{
    const chat=[{id:'chat',created:200,own:true,delivered:false,text:'本机待发'}];
    const letter={dataset:{letterId:'letter',letterCreated:new Date(100).toISOString()}};
    const entries=conversationEntries(chat,[letter]);
    assert.deepEqual(entries.map(row=>row.kind),['letter','chat']);
    assert.equal(entries[1].value,chat[0]);
    assert.equal(entries[0].value,letter);
    assert.equal(chat.length,1);
    assert.equal(chat[0].delivered,false);
    assert.equal(entries.filter(row=>row.kind==='chat').length,1);
});
