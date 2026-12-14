// Package the offline design as one portable HTML file. No runtime dependencies.
const fs = require('node:fs');
const path = require('node:path');

function bundle() {
    const read = (name, encoding = 'utf8') => fs.readFileSync(path.join(__dirname, name), encoding);
    return read('index.html')
        .replace('<link rel="stylesheet" href="style.css">', () => '<style>\n' + read('style.css') + '</style>')
        .replace(/<script src="(\w+\.js)"><\/script>/g, (_, name) => '<script>\n' + read(name) + '</script>')
        .replace(/url\("(\.\.\/Art\/[\w-]+\.(png|jpg))"\)/g, (_, name, type) =>
            'url("data:image/' + (type === 'jpg' ? 'jpeg' : type) + ';base64,' + read(name, 'base64') + '")');
}

if (require.main === module) {
    const destination = path.resolve(__dirname, '../out/Halo-Reloaded.html');
    fs.mkdirSync(path.dirname(destination), { recursive: true });
    fs.writeFileSync(destination, bundle());
    console.log(destination);
}

module.exports = bundle;
