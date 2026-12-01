import { test } from 'node:test';
import assert from 'node:assert/strict';
import { NotificationCursor } from '../../src/WebApp/wwwroot/js/message-notification-cursor.js';
const rows = [
 { id:'a', stamp:'639026000000000000', unread:false },
 { id:'b', stamp:'639025999999999999', unread:true },
 { id:'c', stamp:'639025999999999998', unread:false },
 { id:'d', stamp:'639025999999999997', unread:true },
 { id:'e', stamp:'639025999999999996', unread:false }
];
test('chronological order keeps read notifications in place and retains more than three', () => {
 const cursor = new NotificationCursor(); cursor.replace([...rows].reverse());
 assert.deepEqual(cursor.visible.map(row=>row.id), ['a','b','c','d','e']);
 assert.equal(cursor.canPrevious,false); cursor.move(-1); assert.equal(cursor.current.id,'a');
 cursor.move(4); assert.equal(cursor.current.id,'e'); assert.equal(cursor.canNext,false);
 cursor.move(1); assert.equal(cursor.current.id,'e');
});
test('unread filter advances after marking read and handles the final item', () => {
 const cursor = new NotificationCursor(true); cursor.replace(rows);
 assert.equal(cursor.current.id,'b'); cursor.markRead('b'); assert.equal(cursor.current.id,'d');
 cursor.markRead('d'); assert.equal(cursor.current,undefined); assert.equal(cursor.index,0);
 cursor.filter(false); assert.equal(cursor.visible.length,5); assert.equal(cursor.current.id,'a');
});
test('arrivals do not replace the current notification until refresh and refresh retains selection', () => {
 const cursor = new NotificationCursor(); cursor.replace(rows); cursor.move(2);
 const newer = { id:'new', stamp:'639026000000000001', unread:true };
 assert.equal(cursor.hasNew([newer,...rows]),true); assert.equal(cursor.current.id,'c');
 cursor.replace([newer,...rows]); assert.equal(cursor.current.id,'c'); assert.equal(cursor.index,3);
 assert.equal(cursor.hasNew([newer,...rows]),false);
 assert.equal(cursor.hasNew([{...rows[2],stamp:'639026000000000002'}]),true);
});
