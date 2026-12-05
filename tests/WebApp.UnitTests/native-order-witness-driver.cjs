const assert=require('node:assert/strict');
const fs=require('node:fs/promises');
const path=require('node:path');
const crypto=require('node:crypto');
const {spawn,spawnSync}=require('node:child_process');
const {chromium}=require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT);
const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const env=process.env;

async function startNativeOrderWitness(client,role='customer') {
    const windows=client==='windows';
    const dual=env.ESHOP_ORDER_WITNESS_DUAL_NATIVE==='1';
    const packageId=dual?'cn.jieshanghui.app.wk41acceptance':'cn.jieshanghui.app.listingacceptance';
    const serial=env.ESHOP_TEST_LISTING_DEVICE;
    if(dual&&!windows)assert.ok(serial&&!serial.startsWith('emulator-'),'Specify the isolated Android physical device');
    const web=new URL(env.REPAIR_FIXTURE_WEB), platform=new URL(env.OW_PLATFORM);
    assert.equal(web.hostname,'127.0.0.1');
    assert.equal(platform.hostname,'127.0.0.1');
    const folder=path.join(env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS,'native-driver',role);
    const port=windows?42690:42691;
    const deviceDirectory='files/listing-evidence';
    const identity=role.toUpperCase();
    const config=[web.href,platform.href,'native-order-witness',env[`OW_${identity}_PERSON`],env[`OW_${identity}_TOKEN`],env.OW_CONTACT,role].join('\n');
    const adbRaw=(args,options={})=>spawnSync(env.ESHOP_TEST_LISTING_ADB,['-s',serial,...args],{
        windowsHide:true,timeout:220000,...options
    });
    function adb(args,options={}) {
        const result=adbRaw(args,{encoding:'utf8',...options});
        assert.equal(result.status,0,result.stderr||result.stdout||result.error?.message||args.join(' '));
        return result.stdout.trim();
    }
    const runAs=(code,input)=>adb(['shell',`run-as ${packageId} sh -c '${code}'`],{input});
    let app, seq=0, forwardedPid, connection, activity;
    await fs.mkdir(folder,{recursive:true});
    if(windows) {
        const configPath=path.join(folder,'fixture.txt');
        await fs.writeFile(configPath,config);
        const exe=env.ESHOP_TEST_LISTING_WINDOWS_EXE;
        app=spawn(exe,[],{cwd:path.dirname(exe),env:{...env,
            ESHOP_LISTING_NATIVE_CONFIG:configPath,ESHOP_LISTING_NATIVE_OUTPUT:folder,ESHOP_NATIVE_WITNESS_DEBUG_PORT:String(port)}});
    } else {
        if(dual)assert.notEqual(adb(['shell','getprop','ro.kernel.qemu']),'1','The dual-client run requires an Android physical device');
        const apk=env.ESHOP_TEST_LISTING_ANDROID_APK;
        const installed=adbRaw(['shell','pm','path',packageId],{encoding:'utf8',timeout:5000}).stdout?.trim().split(/\r?\n/)[0];
        const hash=installed?.startsWith('package:')
            ? adbRaw(['shell','sha256sum',installed.slice(8)],{timeout:15000,encoding:'utf8'}).stdout?.trim().split(' ')[0] : null;
        if(hash!==crypto.createHash('sha256').update(await fs.readFile(apk)).digest('hex'))adb(['install','--no-streaming','-r',apk]);
        if(dual) {
            adb(['shell','am','force-stop',packageId]);
            runAs('rm -f files/listing-evidence/native-witness-command.json files/listing-evidence/native-witness-result.json');
        } else adb(['shell','pm','clear',packageId]);
        for(const origin of [web,platform])adb(['reverse','tcp:'+origin.port,'tcp:'+origin.port]);
        runAs('mkdir -p files && cat > files/listing-fixture.txt',config);
        activity=adb(['shell','cmd','package','resolve-activity','--brief','-a','android.intent.action.MAIN',
            '-c','android.intent.category.LAUNCHER',packageId]).split(/\r?\n/).at(-1);
        adb(['shell','input','keyevent','KEYCODE_WAKEUP']);
        adb(['shell','wm','dismiss-keyguard']);
        adb(['shell','am','start','-n',activity]);
    }
    async function readDevice(file) {
        return windows ? fs.readFile(path.join(folder,file)).catch(()=>null) :
            adbRaw(['exec-out','run-as',packageId,'cat',deviceDirectory+'/'+file],{timeout:5000}).stdout;
    }
    async function command(action,input={}) {
        const id=++seq;
        const contents=JSON.stringify({seq:id,action,...input});
        const name='native-witness-command.json';
        if(windows)await fs.writeFile(path.join(folder,name),contents);
        else runAs(`mkdir -p ${deviceDirectory} && cat > ${deviceDirectory}/${name}`,contents);
        for(let n=0;n<175;n++) {
            // A dedicated emulator may time out attaching the cold app process while installing the APK.
            if(!windows&&action==='baseline'&&n>0&&n%28===0&&!adbRaw(['shell','pidof',packageId],{timeout:5000}).stdout?.length)
                adb(['shell','am','start','-n',activity]);
            let result;
            try {result=JSON.parse((await readDevice('native-witness-result.json'))?.toString()||'null');} catch { }
            if(result?.seq===id) {
                assert.ok(!result.error,result.error);
                return result;
            }
            if(app?.exitCode!==null&&app?.exitCode!==undefined)throw Error(`Native app exited ${app.exitCode}`);
            await wait(650);
        }
        throw Error(`Native command did not complete: ${action}`);
    }
    async function page() {
        for(let i=0;i<48;i++) {
            if(!windows) {
                const pid=adbRaw(['shell','pidof',packageId],{encoding:'utf8',timeout:5000}).stdout?.trim().split(' ')[0];
                if(pid&&pid!==forwardedPid) {
                    adb(['forward','tcp:'+port,'localabstract:webview_devtools_remote_'+pid]);
                    forwardedPid=pid;
                }
            }
            try {
                if(!connection?.isConnected())connection=await chromium.connectOverCDP(`http://127.0.0.1:${port}`,{timeout:4000});
                const targets=connection.contexts().flatMap(context=>context.pages());
                for(const target of targets)
                    if(await target.locator('[data-private-chat][data-native]').count())return target;
            } catch { }
            await wait(600);
        }
        throw Error('The native encrypted chat page did not start');
    }
    async function screenshot(output) {
        const file=path.basename(output);
        await command('screenshot',{name:file});
        let data;
        if(windows) data=await readDevice(file);
        else {
            const focused=adb(['shell','dumpsys','window']).split(/\r?\n/).find(line=>line.includes('mCurrentFocus='));
            assert.ok(focused?.includes(packageId),'Keep the isolated Android acceptance app in the foreground for evidence');
            const capture=adbRaw(['exec-out','screencap','-p'],{timeout:12000,maxBuffer:24*1024*1024});
            assert.equal(capture.status,0,'Android display capture failed');
            data=capture.stdout;
        }
        assert.equal(data.subarray(1,4).toString(),'PNG');
        await fs.writeFile(output,data);
    }
    async function close() {
        if(connection?.isConnected())await connection.close().catch(()=>{});
        if(app)app.kill();
        if(!windows) {
            for(const args of [['forward','--remove','tcp:'+port],...([web,platform].map(origin=>['reverse','--remove','tcp:'+origin.port])),
                ['shell','am','force-stop',packageId]]) {try{adb(args);}catch{}}
            try {
                if(dual)runAs('rm -f files/listing-fixture.txt files/listing-evidence/native-witness-command.json files/listing-evidence/native-witness-result.json');
                else adb(['shell','pm','clear',packageId]);
            } catch { }
        }
        await fs.unlink(path.join(folder,'fixture.txt')).catch(()=>{});
    }
    return {command,page,screenshot,close};
}

module.exports={startNativeOrderWitness};
