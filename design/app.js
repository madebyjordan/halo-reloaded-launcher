/* Clickable design. Files, releases, player data and process results are fixtures. */
(() => {
    'use strict';
    const { games, ids, platforms, paths, queue, completion, afterPlay, linkedSetup } = Reloaded;
    const $ = selector => document.querySelector(selector);
    const stage = $('#stage');
    const screen = $('#screen');
    const overlay = $('#overlay');
    const initial = { halo3: 'v1.0.0', odst: 'v0.3.3' };
    const latest = { halo3: 'v1.0.1', odst: 'v0.4.0' };
    const beta = { halo3: 'v1.0.2-beta.1', odst: 'v0.4.1-beta.2' };
    const demo = {
        halo3: { hours: 41, earned: 33, total: 79 },
        odst: { hours: 15, earned: 3, total: 47 }
    };
    const icons = {
        close: 'M5 5l14 14M5 19 19 5',
    };
    const icon = id => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"
        aria-hidden="true"><path d="${icons[id]}"/></svg>`;
    let page, playerReturn, optionsByPlatform;
    const prefs = () => optionsByPlatform[platform];
    const points = name => name === 'Player One' ? 180 : name === 'Pilot' ? 200 + (prefs().pilotOdst || 0) : 0;
    function header() {
        return `<div class="backdrop"><div class="scenery"></div></div>
            <button class="player" data-do="profile" aria-label="Player profile">
                <span class="avatar"></span><span>${prefs().player}<span class="score"><i>G</i> ${points(prefs().player)}</span></span>
            </button><div class="wordmark" aria-label="Halo Reloaded"></div>
            ${button(page && page !== 'Players' ? 'close-menu' : 'menu', (offline ? '<span class="offline">Offline</span>' : '') + (page && page !== 'Players' ? 'Close Menu' : 'Menu'), 'menu')}`;
    }
    const button = (action, label, css = 'text-link', value = '', attrs = '') =>
        `<button class="${css}" data-do="${action}" data-value="${value}" ${attrs}>${label}</button>`;
    const primary = (action, label, value, attrs) => button(action, label, 'cut primary', value, attrs);
    const option = (action, label, detail = '', value = '', attrs = '') =>
        button(action, `<span>${label}${detail ? `<small>${detail}</small>` : ''}</span>`, 'option', value, attrs);
    const line = (label, detail) => `<div class="row"><span>${label}</span><span>${detail}</span></div>`;
    const bottom = (...buttons) => `<div class="bottom">${buttons.join('')}</div>`;
    function sampleSource(id, kind, platform) {
        const { join } = paths(platform, id);
        const game = games[id];
        const file = id === 'halo3' ? 'Halo 3' : 'ODST Disc 1';
        const home = platform === 'windows' ? 'C:\\Users\\Player' : '~';
        if (kind === 'link') {
            const path = platform === 'windows'
                ? join('%LOCALAPPDATA%', 'Programs', id === 'halo3' ? 'Halo 3' : 'Halo 3 ODST', game.slug + '.exe')
                : join(home, 'Games', game.slug + '-x86_64.AppImage');
            return { kind, path };
        }
        return { kind, path: join(home, 'Discs', file + (kind === 'iso' ? '.iso' : '')) };
    }
    const preferences = id => ({ window_mode: 'fullscreen', fps_cap: games[id].fps, vsync: 'auto' });
    function sampleLibrary(platform) {
        const library = {};
        for (const id of ids) {
            library[id] = {
                version: initial[id], owner: 'managed', settings: preferences(id), stats: demo[id],
                root: platforms[platform].library, state: 'ready', maps: id === 'halo3'
            };
        }
        return library;
    }

    let platform = 'windows';
    let active, libraries, retained, setup, offline, dialog, timer, noticeTimer, restoreFocus;
    const library = () => libraries[platform];
    const current = () => library()[active];
    let updating = false;
    const channel = id => prefs().branches[id] || 'Stable';
    const target = id => channel(id) === 'Beta' ? beta[id] : latest[id];
    const canUpdate = id => library()[id]?.owner === 'managed' &&
        library()[id].version !== target(id) && !offline;
    const backToRelease = id => channel(id) === 'Stable' && library()[id].version.includes('-beta.');
    function stopProgress() {
        clearInterval(timer);
        timer = null;
    }
    function clearNotice() {
        clearTimeout(noticeTimer);
        $('#notice').textContent = '';
    }
    function announce(text) {
        clearNotice();
        $('#notice').textContent = text;
        noticeTimer = setTimeout(clearNotice, 2800);
    }
    function reset() {
        stopProgress();
        page = null;
        optionsByPlatform = Object.fromEntries(Object.entries(platforms).map(([key, os]) =>
            [key, { automatic: true, root: os.library, branches: {}, checked: {},
                players: ['Player One', 'Pilot'], player: 'Player One' }]));
        active = 'halo3';
        updating = false;
        offline = false;
        libraries = { windows: sampleLibrary('windows'), linux: sampleLibrary('linux') };
        retained = { windows: {}, linux: {} };
        setup = null;
        render();
    }
    function closeDialog() {
        overlay.replaceChildren();
        dialog = null;
        screen.inert = false;
        if (restoreFocus?.isConnected) restoreFocus.focus({ preventScroll: true });
        restoreFocus = null;
    }
    function openDialog(title, html, kicker = 'Halo Reloaded', locked = false) {
        clearNotice();
        if (!dialog) restoreFocus = document.activeElement;
        dialog = { locked };
        screen.inert = true;
        overlay.innerHTML = `<div class="scrim">
            <section class="dialog" role="dialog" aria-modal="true" aria-labelledby="dialog-title" tabindex="-1">
                <div class="dialog-head">
                    <span class="eyebrow">${kicker}</span>
                    ${locked ? '' : button('close', icon('close'), 'close', '', 'aria-label="Close"')}
                </div>
                <h2 id="dialog-title">${title}</h2>${html}
            </section></div>`;
        const focus = $('.dialog .primary:not(:disabled)') || $('.dialog .option') || $('.dialog');
        focus.focus({ preventScroll: true });
    }
    function render() {
        clearNotice();
        closeDialog();
        stage.dataset.game = setup ? setup.now || setup.main : active;
        stage.classList.toggle('setup', Boolean(setup));
        document.querySelectorAll('.switch button').forEach(el => {
            const value = el.dataset.do === 'platform' ? platform : setup ? 'installer' : 'library';
            el.setAttribute('aria-pressed', String(el.dataset.value === value));
        });
        $('#hint').textContent = setup ? platforms[platform].name + '  /  x86-64' : '↑ ↓  Switch game     ·     Enter  Select';
        screen.innerHTML = page === 'Players' ? players() : page ? menu() : setup ? installer() : launcher();
    }
    function launcher() {
        const game = games[active];
        const selected = current();
        const ready = selected && selected.state === 'ready';
        const rows = ids.map(id => {
            const entry = library()[id];
            const selectedRow = id === active;
            const version = entry?.version || 'Not installed';
            return `<div class="game-row ${selectedRow ? 'active' : ''}">
                ${button('select', `<span class="condensed">${entry ? '' : 'Install '}${games[id].name}</span>`, 'game-name', id,
                    `aria-pressed="${selectedRow}"`)}
                ${selectedRow && entry ? `<span class="version">${version}</span>` : ''}
                ${selectedRow && entry ? button('settings', 'Settings', 'settings') : ''}
            </div>`;
        }).join('');
        const stats = selected?.stats;
        const stat = (number, label) => `<span><strong>${number}</strong><small>${label}</small></span>`;
        const mainAction = !selected ? 'Install' : ready ? 'Play' : 'Set up';
        return `${header()}
            <nav class="rail" aria-label="Choose game">${rows}</nav>
            <div class="actions">
                ${updating ? `<div class="track cut update" role="progressbar" aria-label="Game update" aria-valuemin="0" aria-valuemax="100">
                    <span>UPDATING TO ${target(active)} ...</span><span id="percent"></span></div>
                    ${button('stop-install', 'Cancel', 'text-link cancel-update')}` : canUpdate(active) && ready && (prefs().automatic || prefs().checked[active]) ? button('update',
                    (backToRelease(active) ? 'Switch to ' : 'Update ') + target(active), 'cut update') : ''}
                ${ready && !updating ? button('check-one', '⟳', 'refresh', active, 'aria-label="Check for updates"' + (offline ? ' disabled' : '')) : ''}
                ${!ready ? `<span class="unavailable">${selected ? 'Game files need setup.' : game.media + ' required.'}</span>` : ''}
                ${button('play', mainAction, 'play', '', `aria-label="${mainAction} ${game.name}"`)}
            </div>
            <div class="emblem"></div>
            <div class="stats" title="Completion is the percentage of achievements unlocked.">
                ${stat(stats ? stats.hours + ' HOURS' : '—', 'PLAYTIME')}
                ${stat(stats ? stats.earned + ' of ' + stats.total : '—', 'ACHIEVEMENTS')}
                ${stat(stats ? completion(stats.earned, stats.total) : '—', 'COMPLETION')}
            </div>`;
    }

    function beginSetup(id = 'odst', preview = false) {
        const root = prefs().root;
        page = null;
        setup = {
            main: id, other: id === 'odst' ? 'halo3' : 'odst', root, preview,
            sources: {}, mythic: false, desktop: true, finished: [], running: false
        };
        render();
    }
    function hasMaps() {
        return setup.preview ? setup.main === 'odst' : Boolean(library().halo3?.maps);
    }
    function disc(label, filled, action, value = '') {
        const circle = `<svg viewBox="0 0 192 192" aria-hidden="true">
            <path d="M96 2a94 94 0 1 1-.01 0M96 63a33 33 0 1 0 .01 0"
                fill="${filled ? 'currentColor' : 'none'}" fill-rule="evenodd" stroke="currentColor" stroke-width="4"/>
        </svg>`;
        return button(action, circle + `<span>${label}</span>`, 'disc', value);
    }
    function installer() {
        const { main, sources, mythic, other, running } = setup;
        const name = main === 'odst' ? 'DISC 1' : 'HALO 3';
        const picked = sources[main];
        const maps = hasMaps();
        const legend = sources[other] ? 'HALO 3   +   ODST' :
            maps || mythic ? '' : 'Disc 2 adds optional Halo 3 multiplayer maps';
        return header() + (running ? `<div class="install-work">
                <div class="progress-label">INSTALLING... <span id="percent">0%</span></div>
                <div class="track" role="progressbar" aria-label="Installation" aria-valuemin="0" aria-valuemax="100"><div></div></div>
            </div>` : `<div class="discs">
                ${disc(picked ? name + ' Selected' : 'Install ' + name, !!picked, 'source', main)}
                ${disc(mythic ? 'DISC 2 Selected' : maps ? 'DISC 2 Installed' : 'Install DISC 2', maps || mythic, 'maps')}
            </div><div class="disc-note">${legend}</div>`) + `
            ${button('install', running ? 'Installing' : 'Install', 'play install', '', running ? 'disabled' : '')}
            <div class="install-links${running ? ' working' : ''}">
                ${button('stop-install', 'Cancel')}
                ${button('options', 'Install Options', 'text-link', '', running ? 'disabled' : '')}
            </div>`;
    }
    function installOptions() {
        const { main, other, sources, root, desktop, preview } = setup;
        const pick = (id, kind, text) => option('use-source', text, sources[id]?.kind === kind ? sources[id].path : '', id + '/' + kind);
        const both = preview ? main === 'halo3' : !library()[other];
        openDialog('Install Options', `<div class="stack">
            ${pick(main, 'iso', 'Choose ISO')}
            ${pick(main, 'folder', 'Choose extracted folder')}
            ${pick(main, 'link', 'Link an existing installation')}
            ${!both ? '' : sources[other] ? option('leave-out', 'Leave ' + games[other].name + ' out', sources[other].path) :
                option('source', 'Also install ' + games[other].name, '', other)}
            ${option('location', 'Change library folder', root)}
            ${option('desktop', (desktop ? '✓  ' : '') + 'Install Halo Reloaded for this user', '', '', `aria-pressed="${desktop}"`)}
            ${preview ? option('switch-game', 'Start with ' + games[other].name, '', other) : ''}
        </div>${bottom(primary('close', 'Done'))}`, games[main].media);
    }
    function chooseMaps() {
        const needHalo = setup.main === 'odst' && !setup.sources.halo3 && !setup.preview && !library().halo3;
        const linked = !setup.preview && library().halo3?.owner === 'external';
        const choice = needHalo ? option('source', 'Choose a Halo 3 game disc first', '', 'halo3') :
            linked ? option('close', 'Use the linked Halo 3 setup') :
            option('toggle-maps', setup.mythic ? 'Clear selection' : hasMaps() ? 'Choose replacement Disc 2 ISO' : 'Choose Disc 2 ISO',
                'ODST Disc 2.iso');
        openDialog('ODST Disc 2', `<p>Disc 2 adds multiplayer maps to Halo 3. ODST Campaign and Firefight only require Disc 1.</p>
            <div class="stack">${choice}</div>`, 'Multiplayer');
    }
    function chooseSource(id, error = '') {
        const game = games[id];
        const pick = (kind, label) => option('use-source', label, sampleSource(id, kind, platform).path, id + '/' + kind);
        openDialog(game.media, `<p class="${error ? 'warn' : ''}">${error || 'Choose a sample source for this preview.'}</p>
            <div class="stack">
                ${pick('iso', 'Use disc image')}
                ${pick('folder', 'Use extracted folder')}
                ${id === setup.main ? pick('link', 'Link installed game') : ''}
                ${option('wrong-disc', id === 'odst' ? 'Try ODST Disc 2' : 'Try ODST Campaign Disc 1', 'Check a mismatched disc', id)}
            </div>`, 'Sample files');
    }
    function locationDialog() {
        const os = platforms[platform];
        openDialog('Install location', `<p>Game files and saves stay separate from the launcher.</p>
            <div class="stack">
            ${[os.library, os.alternate].map((path, i) => option('use-location', i ? 'Games folder' : 'Default folder',
                path, String(i), `aria-pressed="${path === (setup?.root || prefs().root)}"`)).join('')}
            </div>`, os.name);
    }
    function simulate(tasks, done) {
        stopProgress();
        let ticks = 0;
        const count = tasks.length * 8;
        const paint = () => {
            const { title, begin, start = 0, duration = count } = tasks[Math.floor(ticks / 8)];
            if (ticks % 8 === 0) begin?.();
            const pct = Math.round(100 * (ticks - start) / duration);
            $('#percent').textContent = pct + '%';
            const track = $('.track');
            track.setAttribute('aria-valuenow', String(pct));
            track.title = title;
            track.style.setProperty('--pct', pct + '%');
        };
        paint();
        timer = setInterval(() => {
            if (++ticks < count) paint();
            else { stopProgress(); done(); }
        }, 110);
    }
    function install() {
        page = null;
        const { main, other, sources, mythic, root } = setup;
        if (!sources[main]) return chooseSource(main);
        if (offline && sources[main].kind !== 'link') {
            return openDialog('Working offline', '<p>Go online to download a new game, or link an existing installation.</p>' +
                bottom(primary('network', 'Go online')));
        }
        const selected = [main, other].filter(id => sources[id]);
        const jobs = queue({ platform, selected, root, sources, versions: Object.fromEntries(ids.map(id => [id, target(id)])),
            mythic: mythic && sources.halo3 ? 'ODST Disc 2.iso' : null });
        const tasks = [];
        setup.running = true;
        for (const [index, job] of jobs.entries()) {
            const stages = job.owner === 'external' ? ['Check installation', 'Link to library'] :
                ['Verify download', ...(job.extract ? ['Extract disc'] : []), 'Check files', 'Prepare game'];
            const start = tasks.length * 8;
            stages.forEach((phase, i) => tasks.push({
                start, duration: stages.length * 8,
                title: games[job.id].name + ' · ' + phase,
                begin: () => {
                    if (i !== 0) return;
                    if (index > 0) commitPreview(jobs[index - 1]);
                    setup.now = job.id;
                    render();
                }
            }));
        }
        simulate(tasks, () => {
            commitPreview(jobs.at(-1));
            if (mythic && library().halo3) library().halo3.maps = true;
            active = main;
            setup = null;
            render();
        });
    }
    function commitPreview(job) {
        if (setup.preview && !setup.finished.length) {
            libraries[platform] = setup.main === 'odst' && !setup.sources.halo3 ? { halo3: sampleLibrary(platform).halo3 } : {};
            retained[platform] = {};
        }
        const linked = job.owner === 'external';
        const previous = !linked && retained[platform][job.id];
        library()[job.id] = {
            owner: job.owner, root: linked ? job.play.program : setup.root,
            version: linked ? initial[job.id] : job.release.version, state: 'ready',
            settings: previous?.settings || preferences(job.id),
            stats: linked ? demo[job.id] : previous?.stats || null, job,
            maps: job.id === 'halo3' && setup.mythic
        };
        setup.finished.push(job.id);
    }
    const sections = ['General', 'Profiles', 'Games', 'Help'];
    let sampleDeadline = 0, sampleTick, firstProfile = 0;
    function profileSettings() {
        const list = prefs().players;
        const rows = list.slice(firstProfile, firstProfile + 3).map((name, i) => {
            const id = i + firstProfile;
            const player = `<span class="avatar"></span><span>${name}<span class="score"><i>G</i> ${points(name)}</span></span>`;
            return `<div>${button('use-player', player, 'profile-tag', id)}
                <span>Created ${['11/12/26', '13/12/26', '14/12/26', '14/12/26'][id]}</span>
                ${button('edit-row', 'Edit', 'text-link', id)}</div>`;
        }).join('');
        const sync = sampleDeadline ?
            `<span>Enter this code on your new device,<br>then confirm the matching number here.</span>
            <span><strong class="sync-code">R53S01</strong>${button('cancel-sync', '<span id="sync-time">5:00</span> Cancel', 'toggle')}</span>` :
            `<span>Copy a profile once between two devices<br>on the same local network.</span>
            <span>${button('get-code', 'Get code', 'toggle')}${button('enter-code', 'Enter code', 'toggle', '', 'aria-pressed="true"')}</span>`;
        const tools = `<div class="profile-tools">${button('profile', 'Switch profile')}${button('create-player', 'Create Profile')}
            ${button('recover', 'Repair profile')}${button('backup', 'Back up now')}${button('restore', 'Restore previous backup')}</div>`;
        return `<div class="profile-list">${rows}
            ${list.length > 3 ? button('more-players', firstProfile ? 'Previous' : 'Next') : ''}</div>
            <h2>Sync Profiles</h2><div class="row profile-sync">${sync}</div>${sampleDeadline ? '' : tools}`;
    }
    function countDown() {
        const remaining = Math.ceil((sampleDeadline - Date.now()) / 1000);
        if (remaining <= 0) return act('cancel-sync');
        $('#sync-time').textContent = Math.floor(remaining / 60) + ':' + String(remaining % 60).padStart(2, '0');
        sampleTick = setTimeout(countDown, 1000);
    }
    function menu() {
        const tab = sections.map(label =>
            button('tab', label, 'game-row' + (page === label ? ' active' : ''), label,
                `aria-pressed="${page === label}"`)).join('');
        const choice = (action, options, selected, key = '') => options.map(value =>
            button(action, value, 'toggle', key + value, `aria-pressed="${value === selected}"`)).join('');
        const branch = id => choice('branch', ['Stable', 'Beta'], channel(id), id + '/');
        const id = setup?.main || active;
        const items = {
            General: `<h2>Releases</h2>
                ${line('Select the update branch for ' + games[id].name, branch(id))}
                ${line('Automatic Updates', choice('auto', ['On', 'Off'], prefs().automatic ? 'On' : 'Off'))}
                <h2>Installation</h2>
                ${line('Change install location', '<span class="path">' + (setup?.root || prefs().root) + '</span>' +
                    button('location', 'Change', 'toggle'))}`,
            Profiles: profileSettings(),
            Games: `<h2>Games</h2>
                ${ids.map(key => line(games[key].name + ' · ' + (library()[key]?.version || 'Not installed'), branch(key))).join('')}
                ${setup ? option('options', 'Install Options') + option('stop-install', 'Return to library') :
                    option('manage', 'Manage games') + (offline ? '' : option('check', 'Check for game updates')) +
                    (current() ? option('settings', games[active].name + ' settings') : '')}`,
            Help: `<h2>Help</h2>${option('recover', 'Trouble signing in?')}
                ${option('issues', 'Report an issue')}${option('launcher-version', 'Launcher updates')}
                ${option('network', offline ? 'Go online' : 'Work offline')}${option('close-menu', 'Exit preview menu')}`
        };
        return `${header()}<nav class="rail sections" aria-label="Menu">${tab}</nav>
            <div class="menu-content">${items[page]}</div><footer class="menu-footer">
            ${button('repo', 'GitHub')}${button('launcher-version', 'Launcher v1.4.0')}</footer>`;
    }

    function players() {
        const cards = prefs().players.map((name, i) => button('use-player',
            `<span class="avatar"></span><span>${name}</span><small>Ⓖ ${points(name)}</small>`,
            'player-card', i, `aria-pressed="${name === prefs().player}"`)).join('');
        return `${header()}<div class="player-picker"><h2>Profiles</h2><div>${cards}
            ${prefs().players.length < 4 ? button('create-player', '<span class="plus">+</span>Create Profile', 'player-card') : ''}
            </div>${button('edit-player', 'Edit Profile')}</div>`;
    }

    function choosePlayer(restore) {
        openDialog(restore ? 'Restore previous backup' : 'Repair profile',
            '<p>Choose a local player to recover in this demo.</p><div class="stack">' +
            prefs().players.map((name, i) => option('use-player', name, 'Halo 3 · ODST', i)).join('') + '</div>');
    }
    function manage() {
        openDialog('Manage games', `<p>Keep your game files, profiles and settings when removing a title.</p>
            <div class="stack">${ids.map(id => {
                const entry = library()[id];
                const status = entry ? entry.version + (entry.owner === 'external' ? ' · Linked' : ' · Installed') : 'Add to library';
                return option(entry ? 'manage-title' : 'add', games[id].name, status, id);
            }).join('')}</div>`);
    }
    function profile() {
        const stats = current()?.stats;
        const breakdown = prefs().player === 'Pilot' && prefs().pilotOdst ? ' · Halo 3 200G · ODST 5G' : '';
        openDialog(prefs().player, `<p>Gamerscore ${points(prefs().player)}G${breakdown}</p><div class="stack">
            ${line('Playtime', stats ? stats.hours + ' hours' : '—')}
            ${line('Achievements', stats ? stats.earned + ' of ' + stats.total : '—')}
            ${line('Completion', stats ? completion(stats.earned, stats.total) : '—')}
        </div><p>Completion is the share of achievements unlocked. A dash means there’s no record available.</p>`, 'Player profile');
    }
    function settings() {
        const entry = current();
        const list = (name, label, options) => `<label class="row">${label}<select name="${name}">
            ${options.map(([value, text]) =>
                `<option value="${value}" ${entry.settings[name] === value ? 'selected' : ''}>${text}</option>`).join('')}
        </select></label>`;
        openDialog('Settings', `<p>Changes apply only to ${games[active].name}.</p>
            <div class="stack">
                ${list('window_mode', 'Window mode', [['fullscreen', 'Fullscreen'], ['borderless', 'Borderless'], ['windowed', 'Windowed']])}
                ${list('fps_cap', 'Frame rate', ['30', '60', '120', '144', '240', '0'].map(v => [v, v === '0' ? 'Uncapped' : v + ' FPS']))}
                ${list('vsync', 'VSync', [['auto', 'Automatic'], ['1', 'On'], ['0', 'Off']])}
                ${entry.owner === 'managed' ? `<label class="row">Update channel<select name="channel">
                    <option>Stable</option><option ${channel(active) === 'Beta' ? 'selected' : ''}>Beta</option>
                </select></label>` : line('Updates', 'Managed externally')}
            </div>
            <p class="filepath">${entry.owner === 'external' ? entry.root :
                paths(platform, active).data + platforms[platform].sep + games[active].config}</p>
            ${bottom(button('repair', 'Repair game files'), button('remove', entry.owner === 'external' ? 'Unlink' : 'Remove', 'secondary danger'),
                primary('save', 'Save'))}`, games[active].name + ' · ' + entry.version);
    }
    function play() {
        if (!current()) return beginSetup(active);
        if (current().state !== 'ready') return repair();
        openDialog(games[active].name, `<p>In the app, Play opens the game directly and returns here when you quit.</p>
            <div class="stack">${line('Version', current().version)}
                ${line('Platform', platforms[platform].name)}
                ${line('Game', current().owner === 'managed' ? 'Installed' : 'Linked')}
            </div>
            ${bottom(button('needs-setup', 'Try missing files'), primary('close', 'Return'))}`, 'Play preview');
    }
    function repair() {
        const external = current().owner === 'external';
        const required = current().state === 'needs-setup';
        if (external && required && active === 'odst') {
            const folder = sampleSource(active, 'folder', platform).path;
            const command = linkedSetup(current().job, folder);
            return openDialog('Finish ODST setup', `<p>ODST needs to prepare this disc folder once for direct play.
                Your linked installation keeps its current saves and settings.</p>
                <p class="filepath">${command.args[2]}</p>
                ${bottom(button('close', 'Later', 'secondary'), primary('run-repair', 'Prepare'))}`, 'Existing installation');
        }
        const title = required ? 'Setup required' : 'Repair game files';
        const note = external ? 'Continue with the linked game’s own setup tool. Its files stay in place.' :
            'Check the installed files and rebuild missing data. Your saves and settings stay in place.';
        openDialog(title, `<p>${required ? 'The game needs fresh disc data or shaders. ' : ''}${note}</p>
            <div class="stack">${line('Source if needed', games[active].media)}</div>
            ${bottom(button('close', 'Cancel', 'secondary'), primary('run-repair', external ? 'Open setup' : 'Repair'))}`, games[active].name);
    }
    function update() {
        if (!canUpdate(active)) return;
        const switching = backToRelease(active);
        const note = switching ? 'Returning to Stable installs an older version.' :
            'Apply this update to ' + games[active].name + ' only.';
        openDialog(switching ? 'Return to Stable?' : 'Update ' + games[active].name, `<p>${note} Your settings and saves stay in place.</p>
            <div class="stack">${line('Installed', current().version)}${line('Available', target(active))}</div>
            ${bottom(button('close', 'Later', 'secondary'), primary('run-update', switching ? 'Switch' : 'Update'))}`,
            channel(active) + ' · ' + platforms[platform].name);
    }
    function checkUpdates(only) {
        openDialog('Game updates', `<div class="stack">${(only ? [only] : ids).map(id => {
            prefs().checked[id] = true;
            const game = library()[id];
            if (!game) return line(games[id].name, 'Not installed');
            if (game.owner === 'external') return line(games[id].name, 'Managed externally');
            if (game.state !== 'ready') return option('manage-title', games[id].name, 'Setup required', id);
            return canUpdate(id) ? option('select-update', games[id].name, channel(id) + ' · ' + game.version + ' → ' + target(id), id)
                : line(games[id].name, game.version + ' · Up to date');
        }).join('')}</div>`, 'Halo Reloaded');
    }
    function runJob(update) {
        page = null;
        updating = update;
        const entry = current();
        const name = games[active].name;
        const tasks = updating ? ['Download package', 'Verify checksum', 'Activate update'] :
            entry.owner === 'external' && active === 'odst' && entry.state === 'needs-setup' ?
                ['Check existing disc folder', 'Prepare ODST for direct play'] :
            entry.owner === 'external' ? ['Open linked setup', 'Check game files'] :
                ['Check game files', 'Prepare game', 'Check installation'];
        if (!update) setup = { main: active, now: active, finished: [], running: true, sources: {} };
        render();
        simulate(tasks.map(title => ({ title })), () => {
            if (update) entry.version = target(active);
            updating = false;
            setup = null;
            entry.state = 'ready';
            render();
            announce(update ? name + ' updated to ' + entry.version : name + ' is ready to play');
        });
    }
    function remove() {
        const linked = current().owner === 'external';
        const verb = linked ? 'Unlink' : 'Remove';
        const note = linked ? 'Only the shortcut is removed. The existing installation stays where it is.' :
            'Only the program is removed. Keep your disc files, saves and profiles for next time.';
        openDialog(verb + ' ' + games[active].name + '?', `<p>${note}</p>
            ${bottom(button('close', 'Cancel', 'secondary'), primary('confirm-remove', verb))}`, 'Manage games');
    }

    function act(action, value) {
        if (sampleDeadline) {
            clearTimeout(sampleTick);
            sampleDeadline = 0;
            if (!['reset', 'platform', 'view'].includes(action)) return render();
        }
        if (action !== 'more-players') firstProfile = 0;
        if (action === 'reset') return reset();
        if (action === 'platform' || action === 'view') {
            if (action === 'platform' && platform === value) return;
            if (action === 'view' && Boolean(setup) === (value === 'installer')) return;
            page = null;
            stopProgress();
            updating = false;
            const installerPreview = action === 'view' ? value === 'installer' : Boolean(setup);
            if (action === 'platform') platform = value;
            if (installerPreview) return beginSetup(setup?.main || 'odst', true);
            setup = null;
            return render();
        }
        if (action === 'stop-install') {
            page = null;
            stopProgress();
            updating = false;
            const saved = setup?.finished[0];
            if (saved) active = saved;
            setup = null;
            render();
            if (saved) announce(games[saved].name + ' is installed. The second game was cancelled.');
            return;
        }
        if (timer) return;
        switch (action) {
        case 'close': closeDialog(); return;
        case 'select': active = value; if (!current()) return beginSetup(active); render(); $('.active .game-name').focus({ preventScroll: true }); return;
        case 'play': return play();
        case 'menu': page = 'General'; break;
        case 'close-menu': page = page === 'Players' ? playerReturn : null; break;
        case 'tab': page = value; break;
        case 'branch': {
            const [id, branch] = value.split('/');
            prefs().branches[id] = branch;
            prefs().checked[id] = true;
            break;
        }
        case 'auto': prefs().automatic = value === 'On'; prefs().checked = {}; break;
        case 'profile':
            if (page !== 'Players') playerReturn = page;
            page = 'Players';
            break;
        case 'edit-player': return profile();
        case 'edit-row':
            if (prefs().players[Number(value)] !== prefs().player)
                return openDialog('Edit ' + prefs().players[Number(value)], option('switch-edit', 'Switch and edit', '', value));
            return profile();
        case 'switch-edit':
            prefs().player = prefs().players[Number(value)];
            render();
            return profile();
        case 'more-players': firstProfile = firstProfile ? 0 : 3; break;
        case 'get-code': return openDialog('Choose a profile to send',
            prefs().players.map(name => option('sample-code', 'Send ' + name)).join(''), 'Offline preview');
        case 'sample-code':
            sampleDeadline = Date.now() + 300000;
            render();
            return countDown();
        case 'enter-code': return openDialog('Enter code',
            '<p>This preview uses sample profiles. No devices will connect.</p>' +
            option('preview-match', 'Use sample code R53S01'), 'Offline preview');
        case 'preview-match': return openDialog('Check the number  483921',
            option('preview-import', 'Simulate approval on the other device'), 'Offline preview');
        case 'preview-import': return openDialog('Import profile',
            '<p>Pilot · Gamerscore 205G · Halo 3 200G · ODST 5G</p>' +
            option('preview-score', 'Update gamerscore only', 'Keep local saves and settings') +
            option('preview-copy', 'Import Halo 3 only', 'Back up and replace matching progress'), 'Offline preview');
        case 'preview-score':
            prefs().pilotOdst = 5;
            render();
            return announce('Gamerscore updated for Pilot · 205G');
        case 'preview-copy':
            prefs().pilotOdst = 5;
            return act('use-player', '1');
        case 'use-player': prefs().player = prefs().players[Number(value)]; page = null; break;
        case 'create-player':
            if (prefs().players.length >= 4) return announce('The preview has four sample profiles.');
            return openDialog('Create Profile', '<p>Try a new local gamertag.</p>' +
                option('add-player', 'Player ' + (prefs().players.length + 1), 'Use this sample gamertag'));
        case 'add-player':
            prefs().player = 'Player ' + (prefs().players.length + 1);
            prefs().players.push(prefs().player);
            page = null;
            break;
        case 'backup': return announce('Sample backup saved for ' + prefs().player);
        case 'recover': case 'restore': return choosePlayer(action === 'restore');
        case 'issues': case 'repo': return openDialog('GitHub', '<p>github.com/madebyjordan/halo-reloaded-launcher' +
            (action === 'issues' ? '/issues' : '') + '</p>', 'Offline preview');
        case 'launcher-version': return openDialog('Launcher updates', '<p>Halo Reloaded 1.4.0 · Up to date</p>', 'Sample version');
        case 'check-one': return checkUpdates(value);
        case 'manage': return manage();
        case 'manage-title': page = null; active = value; render(); return settings();
        case 'settings':
            if (page) { page = null; render(); }
            return settings();
        case 'save':
            for (const select of overlay.querySelectorAll('select')) {
                if (select.name === 'channel') prefs().branches[active] = select.value;
                else current().settings[select.name] = select.value;
            }
            render();
            return announce(games[active].name + ' settings saved');
        case 'options':
            if (page) { page = null; render(); }
            return installOptions();
        case 'switch-game': return beginSetup(value, true);
        case 'maps': return chooseMaps();
        case 'toggle-maps': setup.mythic = !setup.mythic; break;
        case 'desktop': setup.desktop = !setup.desktop; return installOptions();
        case 'leave-out':
            delete setup.sources[setup.other];
            if (setup.other === 'halo3') setup.mythic = false;
            render();
            return installOptions();
        case 'add': page = null; return beginSetup(value);
        case 'location': return locationDialog();
        case 'use-location':
            prefs().root = platforms[platform][value === '0' ? 'library' : 'alternate'];
            if (setup) setup.root = prefs().root;
            break;
        case 'source': return chooseSource(value);
        case 'wrong-disc': return chooseSource(value, value === 'odst'
            ? 'Disc 2 adds Halo 3 maps. Choose ODST Campaign Disc 1.'
            : 'That disc is for ODST. Choose the Halo 3 game disc.');
        case 'use-source': {
            const [id, kind] = value.split('/');
            setup.sources[id] = sampleSource(id, kind, platform);
            if (kind === 'link') {
                delete setup.sources[setup.other];
                setup.mythic = false;
                return install();
            }
            break;
        }
        case 'install': return install();
        case 'check': return checkUpdates();
        case 'update': return update();
        case 'select-update': page = null; active = value; render(); return update();
        case 'run-update': return runJob(true);
        case 'needs-setup': current().state = afterPlay(78); render(); return repair();
        case 'repair': return repair();
        case 'run-repair': return runJob(false);
        case 'remove': return remove();
        case 'confirm-remove':
            if (current().owner === 'managed') retained[platform][active] = current();
            delete library()[active];
            break;
        case 'network': offline = !offline; break;
        default: return;
        }
        render();
    }

    document.addEventListener('click', event => {
        const element = event.target.closest('button[data-do]');
        if (element && !element.disabled) act(element.dataset.do, element.dataset.value);
        else if (event.target.classList.contains('scrim') && !dialog.locked) closeDialog();
    });
    document.addEventListener('keydown', event => {
        if (event.altKey || event.ctrlKey || event.metaKey) return;
        if (dialog) {
            if (event.key === 'Escape' && !dialog.locked) closeDialog();
            if (event.key !== 'Tab') return;
            const items = [...overlay.querySelectorAll('button:not(:disabled), select')];
            const end = items.at(-1);
            if (!end) event.preventDefault();
            else if (event.shiftKey && document.activeElement === items[0]) {
                event.preventDefault();
                end.focus();
            } else if (!event.shiftKey && document.activeElement === end) {
                event.preventDefault();
                items[0].focus();
            }
            return;
        }
        if (page) {
            if (event.key === 'Escape') return act('close-menu');
            if (page !== 'Players' && ['ArrowUp', 'ArrowDown'].includes(event.key)) {
                event.preventDefault();
                const i = sections.indexOf(page) + (event.key === 'ArrowDown' ? 1 : -1);
                act('tab', sections[(i + sections.length) % sections.length]);
            }
            return;
        }
        if (event.key === 'Escape' && (setup || timer)) return act('stop-install');
        if (timer) return;
        if (setup) {
            if (event.key === 'Enter' && !event.target.closest('button')) install();
            return;
        }
        if (event.key === 'ArrowUp' || event.key === 'ArrowDown') {
            event.preventDefault();
            act('select', active === 'halo3' ? 'odst' : 'halo3');
        } else if (event.key === 'Enter' && (!event.target.closest('button') ||
                event.target.closest('.active .game-name'))) {
            event.preventDefault();
            play();
        }
    });
    reset();
})();
