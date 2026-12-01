const paths={
 emoji:['M8 9h.01M16 9h.01','M7 14c2 4 8 4 10 0','M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0'],
 image:['M3 3h18v18H3z','M3 16l6-6 4 4 3-3 5 5','M15 7h.01'],
 file:['M8 13l7-7a3 3 0 0 1 4 4l-9 9a5 5 0 0 1-7-7l10-10','M8 13l7-7'],
 voice:['M9 4a3 3 0 0 1 6 0v7a3 3 0 0 1-6 0z','M5 10v1a7 7 0 0 0 14 0v-1','M12 18v4M8 22h8'],
 witness:['M12 2l8 3v6c0 5-4 8-8 11-4-3-8-6-8-11V5z','M8 12l3 3 5-6'],
 send:['M3 3l19 9-19 9 4-9z','M7 12h15'],
 queue:['M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0','M12 6v6l4 2'],
 play:['M8 4l12 8-12 8z'],
 pause:['M8 4v16M16 4v16'],
 more:['M5 12h.01M12 12h.01M19 12h.01']
};
export function composerIcon(button,kind,caption){
 const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
 svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('fill','none');svg.setAttribute('stroke','currentColor');
 svg.setAttribute('stroke-width','1.6');svg.setAttribute('stroke-linecap','round');svg.setAttribute('stroke-linejoin','round');svg.setAttribute('aria-hidden','true');
 for(const d of paths[kind]){const p=document.createElementNS(svg.namespaceURI,'path');p.setAttribute('d',d);svg.append(p);}
 const label=document.createElement('span');label.className='composer-icon-label';label.textContent=caption;
 button.replaceChildren(svg,label);button.classList.add('composer-icon');button.setAttribute('aria-label',caption);button.title=caption;
}
