const fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'..');
const server=path.join(root,'Identity.API','ContactDiscoveryRuntime');
const web=path.join(root,'WebApp','wwwroot','contact-discovery');
const crypto=require('node:crypto');
const digest=file=>crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const inputs=['server.cjs','client.js','build.cjs','package.json','package-lock.json'];
const manifest=()=>({version:1,sources:Object.fromEntries(inputs.map(name=>[name,digest(path.join(__dirname,name))])),outputs:{'server.cjs':digest(path.join(server,'server.cjs')),'psi-client.js':digest(path.join(web,'psi-client.js'))}});
const manifestPath=path.join(server,'manifest.json');
if(process.argv.includes('--verify')){
 if(JSON.stringify(JSON.parse(fs.readFileSync(manifestPath,'utf8')))!==JSON.stringify(manifest()))throw Error('PSI source/artifact mismatch. Run npm ci && npm run build in ContactDiscovery.Runtime.');
 console.log('PSI source and artifacts verified');process.exit(0);
}
const esbuild=require('esbuild');
fs.mkdirSync(server,{recursive:true});fs.mkdirSync(web,{recursive:true});
esbuild.buildSync({entryPoints:[path.join(__dirname,'server.cjs')],bundle:true,platform:'node',outfile:path.join(server,'server.cjs'),minify:true,legalComments:'eof'});
esbuild.buildSync({entryPoints:[path.join(__dirname,'client.js')],bundle:true,platform:'browser',external:['fs','path','url','crypto'],outfile:path.join(web,'psi-client.js'),minify:true,legalComments:'eof'});
for(const destination of [server,web]){
 fs.copyFileSync(path.join(__dirname,'node_modules/@openmined/psi.js/LICENSE'),path.join(destination,'OpenMined-LICENSE.txt'));
}
fs.writeFileSync(manifestPath,JSON.stringify(manifest(),null,2)+'\n');
