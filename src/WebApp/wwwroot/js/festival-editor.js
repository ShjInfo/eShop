(()=>{const form=document.querySelector('[data-festival-editor]'),preview=document.querySelector('[data-festival-preview]');if(!form||!preview)return;
preview.addEventListener('click',event=>{if(event.target.closest('.festival-invitation'))event.preventDefault();});
form.addEventListener('input',()=>{const get=name=>form.elements[name]?.value||'',d=preview.querySelector('details');if(!d)return;
d.className=`festival-creative theme-${get('Theme')} font-${get('Typography')} motion-${get('Animation')}`;
const glyph={lantern:'🏮',moon:'☾',flower:'✿',gift:'🎁',snow:'❄',leaf:'🍃',star:'✦'}[get('Icon')]||'✦';d.querySelectorAll('.festival-glyph,.festival-large-glyph').forEach(x=>x.textContent=glyph);d.querySelector('summary strong').textContent=get('Name');d.querySelector('h2').textContent=get('Headline')||get('Name');d.querySelector('section p').textContent=get('Description');d.querySelector('.festival-invitation').textContent=get('Invitation')+' ↗';d.querySelector('.festival-eyebrow').textContent=get('Date')+' · '+get('LunarText');
const today=new Date(Date.now()+8*3600000).toISOString().slice(0,10),days=Math.round((Date.parse(get('Date')+'T00:00:00Z')-Date.parse(today+'T00:00:00Z'))/86400000);d.querySelector('.festival-count').textContent=days===0?'就在今天':days<0?'节日回顾':`还有 ${days} 天`;
});})();
