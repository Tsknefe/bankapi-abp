// "abp install-libs" komutunun yaptığını, ABP CLI kurmadan yapar:
// node_modules içindeki her abp.resourcemapping.js dosyasının "mappings" kurallarına göre
// istemci kütüphanelerini wwwroot/libs altına kopyalar. Docker imajında ABP CLI (.NET aracı)
// ve büyük apt paketleri indirmemek için kullanılır.
//
// Kullanım (proje klasöründe, npm install'dan sonra):  node ../../scripts/install-libs.mjs
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';

const projectDir = process.cwd();
const nodeModules = path.join(projectDir, 'node_modules');
const libsDir = path.join(projectDir, 'wwwroot', 'libs');
const require = createRequire(path.join(projectDir, 'noop.js'));

function findMappingFiles(dir, depth = 0, out = []) {
    if (depth > 2 || !fs.existsSync(dir)) return out;
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        if (!entry.isDirectory() || entry.name === 'node_modules') continue;
        const full = path.join(dir, entry.name);
        const mapping = path.join(full, 'abp.resourcemapping.js');
        if (fs.existsSync(mapping)) out.push(mapping);
        if (entry.name.startsWith('@')) findMappingFiles(full, depth + 1, out);
    }
    return out;
}

function resolvePath(p) {
    return p
        .replace(/^@node_modules\//, nodeModules + '/')
        .replace(/^@libs\//, libsDir + '/');
}

// Yalnızca son bölümde '*' joker karakteri desteklenir (ABP eşlemelerinde kullanılan biçim).
function expand(source) {
    const dir = path.dirname(source);
    const pattern = path.basename(source);
    if (!pattern.includes('*')) return fs.existsSync(source) ? [source] : [];
    if (!fs.existsSync(dir)) return [];
    const regex = new RegExp('^' + pattern.split('*').map(s => s.replace(/[.+?^${}()|[\]\\]/g, '\\$&')).join('.*') + '$');
    return fs.readdirSync(dir, { withFileTypes: true })
        .filter(e => e.isFile() && regex.test(e.name))
        .map(e => path.join(dir, e.name));
}

fs.rmSync(libsDir, { recursive: true, force: true });

const mappingFiles = [...findMappingFiles(nodeModules), path.join(projectDir, 'abp.resourcemapping.js')]
    .filter(f => fs.existsSync(f));

let copied = 0;
const missing = [];
for (const file of mappingFiles) {
    const { mappings = {} } = require(file);
    for (const [from, to] of Object.entries(mappings)) {
        const sources = expand(resolvePath(from));
        if (sources.length === 0) {
            missing.push(from);
            continue;
        }
        const targetDir = resolvePath(to);
        fs.mkdirSync(targetDir, { recursive: true });
        for (const src of sources) {
            fs.copyFileSync(src, path.join(targetDir, path.basename(src)));
            copied++;
        }
    }
}

console.log(`install-libs: ${copied} dosya kopyalandı -> ${path.relative(projectDir, libsDir)}`);
if (missing.length > 0) {
    console.error('install-libs: bulunamayan kaynaklar:\n  ' + missing.join('\n  '));
    process.exit(1);
}
