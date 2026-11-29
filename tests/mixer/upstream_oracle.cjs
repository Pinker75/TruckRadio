// Execute the original JS transition with a virtual DOM/audio/animation clock; no network.
const fs=require('fs'),vm=require('vm'),path=require('path');
const root=path.resolve(__dirname,'../..'),lab=path.join(root,'lab/stage4b');
const source=fs.readFileSync(path.join(root,'source/ets2-local-radio/web/lib/js/main.js'),'utf8');
const code=source.slice(source.indexOf('function setRadioStation('),source.indexOf('function setFavouriteStation('));
let now=0,events=[],replacementTimes=[];
const nodes={};
for(const id of ['player','switchStation','whitenoise']) {
 const node={value:id==='player'?1:0,ramp:null,play(){},pause(){}};
 Object.defineProperty(node,'volume',{get(){const r=this.ramp;if(!r)return this.value;const t=Math.max(0,Math.min(1,(now-r.start)/r.duration));return r.from+(r.to-r.from)*(r.linear?t:(1-Math.cos(Math.PI*t))/2);},set(v){this.value=v;this.ramp=null;}});
 Object.defineProperty(node,'src',{set(v){replacementTimes.push(now);}});nodes[id]=node;
}
function $(selector){const n=nodes[selector.replace('#','')];return {stop(){if(n?.ramp)n.ramp.active=false;if(n){const v=n.volume;n.ramp=null;n.value=v;}return this;},animate(props,duration,easing,callback){const r={start:now,from:n.volume,to:props.volume,duration,linear:easing==='linear',active:true};n.ramp=r;const cb=typeof easing==='function'?easing:callback;events.push({at:now+duration,run(){if(r.active){n.value=r.to;n.ramp=null;if(cb)cb();}}});return this;},attr(name,value){if(name==='src'&&value!==undefined)n.src=value;return this;},removeAttr(){return this;},html(){return this;}};}
$.get=()=>{};
const url='https://synthetic.invalid/new.mp3';
const context={$,document:{getElementById:id=>nodes[id]},conn:null,controlRemote:false,g_current_url:'',g_current_country:'r',g_countries:{r:{whitenoise:0}},g_whitenoise:true,g_volume:.8,g_skinConfig:{whitenoise:true},g_hls:null,g_api:'',stations:{r:[{url,name:'synthetic',logo:''}]},country_properties:{r:{name:'r'}},refreshStations(){},scrollToStation(){},togglePlayVisual(){},calculateReception(){return 0;},getFullLogoUrl(){return '';},setTimeout(fn,ms){events.push({at:now+ms,run:fn});},Math};
vm.createContext(context);vm.runInContext(code,context);context.setRadioStation(url,'r',0);
const rows=[];
for(const at of [0,250,1000,1999,2000,2100,2500,4199,4200,4210,4225,4250,4300,4399,4400,4500]) {
 while(true){events.sort((a,b)=>a.at-b.at);if(!events.length||events[0].at>at)break;const event=events.shift();now=event.at;event.run();}
 now=at;rows.push({atMs:at,radio:nodes.player.volume,transitionNoise:nodes.switchStation.volume,geographicNoise:nodes.whitenoise.volume,geographyEnabled:context.g_whitenoise});
}
fs.mkdirSync(lab,{recursive:true});fs.writeFileSync(path.join(lab,'upstream-transition-oracle.json'),JSON.stringify({source:'58596d4dcc2eca65694ece5cd22300f18f3d8cda',replacementTimes,rows},null,2)+'\n');
