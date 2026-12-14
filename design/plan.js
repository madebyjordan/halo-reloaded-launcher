// Executable design contract. Builds data only. No filesystem, network or process access.
const Reloaded = (() => {
    'use strict';

    const games = {
        halo3: {
            name: 'Halo 3', slug: 'Halo3', repo: 'madebyjordan/halo-3-reloaded',
            media: 'Halo 3 game disc', marker: 'maps/005_intro.map', titleId: '4D5307E6',
            config: 'halo3.ini', fps: '30', modes: 'Campaign · Multiplayer · Forge'
        },
        odst: {
            name: 'ODST', slug: 'Halo3ODST', repo: 'madebyjordan/odst-reloaded',
            media: 'ODST Campaign Disc 1', marker: 'maps/h100.map', titleId: '4D530877',
            config: 'halo3_odst.ini', fps: '60', modes: 'Campaign · Firefight'
        }
    };
    const platforms = {
        windows: {
            name: 'Windows', sep: '\\', library: '%LOCALAPPDATA%\\Programs\\Halo Reloaded',
            data: '%LOCALAPPDATA%\\Halo Reloaded', alternate: 'D:\\Games\\Halo Reloaded'
        },
        linux: {
            name: 'Linux', sep: '/', library: '~/.local/share/halo-reloaded',
            data: '~/.local/share/halo-reloaded', alternate: '~/Games/Halo Reloaded'
        }
    };
    const ids = Object.keys(games);

    function paths(platform, id, root) {
        if (!ids.includes(id) || !Object.hasOwn(platforms, platform)) throw Error('Unknown game or platform');
        const os = platforms[platform];
        const join = (...parts) => parts.join(os.sep);
        return {
            join, library: root || os.library,
            packages: join(root || os.library, 'games', id),
            content: join(root || os.library, 'content', id),
            data: join(os.data, 'data', id)
        };
    }

    // These are display paths. A native host resolves known folders and XDG_DATA_HOME first.
    function plan({ platform, id, source, version, root, mythic }) {
        const { join, packages, content, data } = paths(platform, id, root);
        const game = games[id];
        const windows = platform === 'windows';
        if (!source?.path || !['iso', 'folder', 'link'].includes(source.kind)) {
            throw Error('Choose a disc image, extracted folder or existing installation.');
        }
        if (mythic && (id !== 'halo3' || source.kind === 'link')) {
            throw Error('Import ODST Disc 2 only with a managed Halo 3 installation.');
        }
        const command = (program, ...args) => ({ program, args });
        if (source.kind === 'link') {
            return {
                id, owner: 'external', play: command(source.path, '--play'),
                maintenance: command(source.path, '--setup', '--no-update', '--jobs', '1')
            };
        }
        const legacyOdst = !windows && id === 'odst' && /^v?\d+\.\d+\.\d+\.\d+$/.test(version);
        if (!legacyOdst && !/^v?\d+\.\d+\.\d+(-beta\.\d{1,5})?$/.test(version)) throw Error('Invalid release tag');
        const asset = windows ? game.slug + '-Windows-Portable.zip'
            : game.slug + '-' + version + '-Linux-x86_64.tar.gz';
        const bundle = join(packages, 'hr-{install-id}');
        const entry = join(bundle, windows ? game.slug + '.exe' : 'AppRun');
        const xiso = windows ? join(bundle, 'bin', 'xiso.exe') : join(bundle, 'usr', 'bin', 'xiso');
        const disc = source.kind === 'iso' ? join(content, 'hr-{install-id}') : source.path;
        const common = ['--disc', disc, '--data', data, '--config', join(data, game.config)];
        return {
            id, owner: 'managed', data, disc, bundle,
            release: { repo: game.repo, version, asset, checksum: asset + '.sha256' },
            env: { RECOMPLAUNCHER: '1', RECOMPLAUNCHER_DATA: data },
            extract: source.kind === 'iso' ? command(xiso, 'extract', '--progress', source.path, disc) : null,
            required: ['default.xex', game.marker],
            prepare: command(entry, '--prepare', '--disc', disc, '--jobs', '1', '--data', join(data, '.work-{id}', 'prepared'),
                '--config', join(data, '.work-{id}', 'prepared', game.config), ...(mythic ? ['--odst-dlc=' + mythic] : [])),
            play: command(entry, '--play', ...common, ...(id === 'halo3' ? ['--dlc', join(data, 'launcher-dlc')] : []))
        };
    }

    // ODST's GUI setup does not write setup.ready. Offer this once after exit 78,
    // using the linked installation's normal data rules and its verified disc folder.
    function linkedSetup(job, verifiedFolder) {
        if (job.owner !== 'external') throw Error('Expected a linked installation.');
        if (job.id === 'odst' && verifiedFolder) {
            return { program: job.play.program, args: ['--prepare', '--disc', verifiedFolder, '--jobs', '1'] };
        }
        return job.maintenance;
    }

    function queue({ platform, selected, sources, versions, root, mythic }) {
        const order = [...new Set(selected)].filter(id => ids.includes(id));
        if (!order.length) throw Error('Select at least one game.');
        return order.map(id => plan({
            platform, id, source: sources[id], version: versions[id], root,
            mythic: id === 'halo3' ? mythic : null
        }));
    }

    function afterPlay(code) {
        if (code === 78) return 'needs-setup';
        return code === 0 ? 'ready' : 'launch-failed';
    }

    function completion(earned, total) {
        if (!Number.isInteger(total) || total <= 0 || !Number.isInteger(earned) || earned < 0 || earned > total) {
            return '—';
        }
        return Math.round(100 * earned / total) + '%';
    }

    return { games, platforms, ids, paths, plan, queue, linkedSetup, afterPlay, completion };
})();

if (typeof module !== 'undefined') module.exports = Reloaded;
