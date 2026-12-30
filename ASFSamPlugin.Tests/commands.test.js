"use strict";

// www/commands.js without a browser: node --test ASFSamPlugin.Tests/commands.test.js
const assert = require("node:assert/strict");
const test = require("node:test");
const { matching, reading } = require("../ASFSamPlugin/www/commands.js");

const BOTS = ["Alpha", "Beta"];
const read = (text) => reading(text, BOTS);

test("what to offer follows the word being typed", () => {
	assert.equal(read("sa"), null);
	assert.equal(read("status Al"), null);
	assert.equal(read("samhelp "), null);
	assert.deepEqual(read("samu").what, ["command"]);
	assert.deepEqual(read("samschedule b").what, ["bot"]);
	assert.deepEqual(read("samlist lan").what, ["bot", "game"]);
	assert.deepEqual(read("samlist Alpha lan").what, ["game"]);
	assert.deepEqual(read("samunlock 480 wi").what, ["achievement"]);
	assert.equal(read("samunlock 480 wi").appID, "480");
	assert.equal(read("samunlock 480 wi").bots, null);
	assert.equal(read("samlist Alpha 480 "), null);
	assert.equal(read("samschedule Alpha "), null);
});

test("bots and achievements can be lists, a game can't", () => {
	const names = read("samunlock alpha,BETA 480 ACH_A,wi");
	assert.deepEqual([names.what, names.bots, names.appID, names.piece, names.taken], [["achievement"], "alpha,BETA", "480", "wi", ["ach_a"]]);
	assert.equal("samunlock alpha,BETA 480 ACH_A,wi".slice(0, names.start), "samunlock alpha,BETA 480 ACH_A,");
	assert.deepEqual(read("samlist @ONLINE 7").what, ["game"]);
	assert.equal(read("samunlock Alpha 480,7").piece, "480,7");
});

test("matches start with the text first, by value or name, and leave out what is there already", () => {
	const items = [["1", "Swift"], ["2", "Wind It Up"], ["12", "Other"]].map(([value, label]) => ({ value, label }));
	const values = (piece, taken = []) => matching(items, { piece, taken }).map((item) => item.value);
	assert.deepEqual(values("wi"), ["2", "1"]);
	assert.deepEqual(values(""), ["1", "2", "12"]);
	assert.deepEqual(values("", ["2"]), ["1", "12"]);
	assert.deepEqual(values("12"), []);
	assert.deepEqual(values("nothing"), []);
});
