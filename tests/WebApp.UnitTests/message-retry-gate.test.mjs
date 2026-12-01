import {test} from 'node:test';
import assert from 'node:assert/strict';
import {retryGate} from '../../src/WebApp/wwwroot/private-chat/retry-gate.mjs';

test('429 obeys retry-after and exponential cooldown; permission failures are not throttles',()=>{
    let now=0;const gate=retryGate(()=>now);
    assert.equal(gate.limited({status:403}),false);assert.equal(gate.blocked,false);
    assert.equal(gate.limited({status:429}),true);assert.equal(gate.seconds,10);
    now=9999;assert.equal(gate.blocked,true);now=10000;assert.equal(gate.blocked,false);
    gate.limited({status:429});assert.equal(gate.seconds,20);
    now+=20000;gate.limited({status:429,retryAfterSeconds:45});assert.equal(gate.seconds,45);
    now+=45000;assert.equal(gate.blocked,false);
});
