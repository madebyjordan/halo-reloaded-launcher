// Offline contract checks. Optionally pass the Halo 3 and ODST checkout paths.
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { games, ids, queue, plan, platforms, linkedSetup, afterPlay, completion } = require('./plan.js');
const manifest = root => JSON.parse(fs.readFileSync(path.join(root, 'recomplauncher.json'), 'utf8'));
const manifests = {};
if (process.argv[2]) manifests.halo3 = manifest(path.resolve(process.argv[2]));
if (process.argv[3]) manifests.odst = manifest(path.resolve(process.argv[3]));

const versions = { halo3: 'v1.0.1', odst: 'v0.4.0' };
const iso = { kind: 'iso', path: 'Game discs/Halo 3.iso' };
const folder = { kind: 'folder', path: 'Game discs/ODST' };
const sources = { halo3: iso, odst: folder };
const mythic = 'Game discs/Disc 2.iso';
for (const platform of Object.keys(platforms)) {
    const windows = platform === 'windows';
    const root = platforms[platform].alternate;
    const opts = { platform, versions, sources, root, mythic };
    const jobs = queue({ ...opts, selected: ['odst', 'halo3'] });
    const [odst, halo3] = jobs;
    assert.deepEqual(jobs.map(job => job.id), ['odst', 'halo3']);
    assert.notEqual(halo3.data, odst.data);
    assert.notEqual(halo3.bundle, odst.bundle);
    assert.equal(halo3.extract.args[2], iso.path);
    assert.equal(halo3.extract.args[3], halo3.disc);
    assert.ok(halo3.disc.startsWith(root));
    assert.ok(!halo3.data.startsWith(root));
    assert.equal(odst.extract, null);
    assert.equal(odst.disc, folder.path);
    assert.deepEqual(halo3.prepare.args.slice(-1), ['--odst-dlc=' + mythic]);
    assert.ok(!odst.prepare.args.includes('--odst-dlc=' + mythic));
    assert.ok(!odst.play.args.includes('--dlc'));
    assert.ok(!halo3.play.args.includes('--odst-dlc=' + mythic));
    assert.ok(!plan({ platform, id: 'halo3', source: iso, version: versions.halo3 })
        .prepare.args.some(a => a.startsWith('--odst-dlc')));
    assert.throws(() => queue({ ...opts, selected: [] }), /Select/);
    assert.throws(() => plan({ platform, id: 'odst', source: iso, mythic }), /Disc 2/);
    for (const job of jobs) {
        const { id, bundle, release, env, prepare, play, data, required } = job;
        const game = games[id];
        assert.equal(queue({ ...opts, selected: [id] }).length, 1);
        assert.equal(release.asset, windows ? game.slug + '-Windows-Portable.zip' :
            game.slug + '-' + versions[id] + '-Linux-x86_64.tar.gz');
        assert.equal(release.checksum, release.asset + '.sha256');
        assert.ok(bundle.startsWith(root));
        assert.deepEqual(env, { RECOMPLAUNCHER: '1', RECOMPLAUNCHER_DATA: data });
        assert.equal(prepare.program, play.program);
        assert.ok(play.program.endsWith(windows ? game.slug + '.exe' : '/AppRun'));
        assert.equal(prepare.args[0], '--prepare');
        assert.equal(play.args[0], '--play');
        for (const command of [prepare, play]) {
            assert.ok(!command.args.includes('--iso'));
            assert.equal(command.args[command.args.indexOf('--disc') + 1], job.disc);
            const expected = command === prepare ? [data, '.work-{id}', 'prepared'].join(platforms[platform].sep) : data;
            assert.equal(command.args[command.args.indexOf('--data') + 1], expected);
            assert.ok(command.args[command.args.indexOf('--config') + 1].endsWith(game.config));
        }
        const input = { kind: 'link', path: windows ? game.slug + '.exe' : game.slug + '-x86_64.AppImage' };
        const link = plan({ platform, id, source: input });
        assert.deepEqual(link.play, { program: input.path, args: ['--play'] });
        assert.equal(link.release, undefined);
        assert.equal(link.env, undefined);
        assert.deepEqual(linkedSetup(link), link.maintenance);
        assert.deepEqual(linkedSetup(link, folder.path).args, id === 'odst'
            ? ['--prepare', '--disc', folder.path, '--jobs', '1'] : ['--setup', '--no-update', '--jobs', '1']);
        assert.throws(() => linkedSetup(job));
        assert.throws(() => plan({ platform, id, source: iso, version: '../bad' }));
        assert.throws(() => plan({ platform, id, version: versions[id] }));
        const ref = manifests[id];
        if (!ref) continue;
        const base = ref.inputs.find(item => item.role === 'game');
        assert.equal(release.repo, ref.repo);
        assert.ok(base.check.ids.includes(game.titleId));
        assert.deepEqual(required, [base.check.xdvdfs, base.check.file]);
        assert.ok(ref.start.program.includes(input.path));
        assert.ok(ref.prepare.program.includes(input.path));
        assert.equal(ref.config[0].file[0].path, '{data}/' + game.config);
        assert.equal(ref.settings.find(item => item.id === 'fps_cap').defaults['display/fps_cap'], game.fps);
        assert.ok(ref.exit_codes['78']);
        // Compare with both projects' argument templates after resolving inputs.
        const resolve = arg => arg.replace('{input:game}', job.disc).replace('{input:dlc1}', mythic)
            .replace('{data}', data).replaceAll('/', platforms[platform].sep);
        const normalize = args => args.map(a => a.replaceAll('/', platforms[platform].sep));
        const playArgs = play.args.slice();
        playArgs.splice(playArgs.indexOf('--data'), 2);
        assert.deepEqual(normalize(playArgs), ref.start.args.map(resolve));
        const prepArgs = prepare.args.slice();
        assert.deepEqual(prepArgs.splice(prepArgs.indexOf('--jobs'), 2), ['--jobs', '1']);
        prepArgs.splice(prepArgs.indexOf('--data'), 4);
        assert.deepEqual(normalize(prepArgs), ref.prepare.args.map(resolve));
    }
}
assert.equal(afterPlay(78), 'needs-setup');
assert.equal(afterPlay(0), 'ready');
assert.equal(afterPlay(1), 'launch-failed');
assert.equal(completion(33, 79), '42%');
assert.equal(completion(3, 47), '6%');
assert.equal(completion(0, 0), '—');
assert.equal(completion(33, 29), '—');
// Drive the preview's real event handlers with an in-memory document. No browser or game is started.
function checkMenu(platform) {
    const listeners = {};
    const elements = new Map();
    function field(selector) {
        if (!elements.has(selector)) elements.set(selector, {
            innerHTML: '', dataset: {}, classList: { toggle() {} }, focus() {},
            replaceChildren() { this.innerHTML = ''; }
        });
        return elements.get(selector);
    }
    const document = {
        querySelector: field, querySelectorAll: () => [],
        addEventListener(name, handler) { listeners[name] = handler; }
    };
    const script = fs.readFileSync(path.join(__dirname, 'app.js'), 'utf8');
    require('node:vm').runInNewContext(script, {
        document, Reloaded: require('./plan.js'), clearTimeout() {}, clearInterval() {}, setTimeout() {}
    });
    const screen = field('#screen');
    const overlay = field('#overlay');
    const click = (action, value = '') => {
        const view = overlay.innerHTML || screen.innerHTML;
        assert.ok(view.includes('data-do="' + action + '"' + (value ? ' data-value="' + value + '"' : '')),
            'Missing ' + action + ' ' + value);
        listeners.click({ target: { closest: () => ({ dataset: { do: action, value } }) } });
    };
    const key = key => listeners.keydown({ key, preventDefault() {} });
    listeners.click({ target: { closest: () => ({ dataset: { do: 'platform', value: platform } }) } });
    click('menu');
    click('branch', 'halo3/Beta');
    click('auto', 'Off');
    click('location');
    click('use-location', '1');
    assert.ok(screen.innerHTML.includes(platforms[platform].alternate));
    key('ArrowDown');
    assert.match(screen.innerHTML, /Your devices/);
    click('get-code');
    assert.match(screen.innerHTML, /R53S01/);
    click('cancel-sync');
    assert.ok(!screen.innerHTML.includes('R53S01'));
    click('enter-code');
    click('preview-match');
    assert.match(overlay.innerHTML, /048392/);
    click('preview-approve');
    assert.ok(screen.innerHTML.includes('Pilot') && screen.innerHTML.includes('Your devices'));
    assert.match(screen.innerHTML, /Windows PC<br>Mac/);
    click('remove-device');
    assert.ok(!screen.innerHTML.includes('Windows PC<br>'));
    click('profile');
    key('Escape');
    click('profile');
    click('use-player', '1');
    assert.ok(screen.innerHTML.includes('Pilot'));
    assert.match(screen.innerHTML, /200/);
    assert.ok(!screen.innerHTML.includes('data-do="update"'));
    click('check-one', 'halo3');
    assert.ok(overlay.innerHTML.includes('Beta') && !overlay.innerHTML.includes('ODST'));
    key('Escape');
    click('menu');
    click('tab', 'Games');
    assert.match(screen.innerHTML, /data-value="odst\/Stable" aria-pressed="true"/);
    click('tab', 'Help');
    click('network');
    click('close-menu');
    assert.match(screen.innerHTML, /aria-label="Check for updates" disabled/);
}
for (const platform of Object.keys(platforms)) checkMenu(platform);
const html = require('./bundle.cjs')();
assert.equal((html.match(/data:image\/png;base64,/g) || []).length, 5);
assert.equal((html.match(/data:image\/jpeg;base64,/g) || []).length, 2);
assert.doesNotMatch(html, /\.\.\/Art|class="wizard"/);
assert.doesNotMatch(html, /<script src=|<link rel="stylesheet"|href="assets\//);
console.log('OK · Windows and Linux · managed, linked, setup, play, recovery, offline bundle');
if (Object.keys(manifests).length) console.log('Checked against local manifests: ' + Object.keys(manifests).join(', '));
