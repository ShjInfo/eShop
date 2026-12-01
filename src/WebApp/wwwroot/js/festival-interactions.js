(()=>{if(window.jshFestivalInteractions)return;window.jshFestivalInteractions=true;
document.addEventListener('click',event=>{const close=event.target.closest('.festival-close');if(close){const details=close.closest('details');details.open=false;details.querySelector('summary').focus();}
const invitation=event.target.closest('.festival-invitation');if(invitation&&document.querySelector('[data-map-shop-keyword]')){event.preventDefault();const input=document.querySelector('[data-map-shop-keyword]');input.value=new URL(invitation.href).searchParams.get('festivalSearch')||'';invitation.closest('details').open=false;input.form.requestSubmit();input.focus();}});
document.addEventListener('keydown',event=>{if(event.key==='Escape')document.querySelectorAll('.festival-creative[open]').forEach(d=>{d.open=false;d.querySelector('summary').focus();});});
const query=new URLSearchParams(location.search).get('festivalSearch');if(query){const input=document.querySelector('[data-map-shop-keyword]');if(input){input.value=query;input.form.requestSubmit();}}
})();
