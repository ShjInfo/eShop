document.addEventListener('DOMContentLoaded',()=>{
    for(const form of document.querySelectorAll('[data-featured-editor]')){
        const rows=Array.from(form.querySelectorAll('.featured-editor-row'));
        const status=form.querySelector('[data-featured-editor-status]');
        function paint(){
            const values=rows.map(row=>row.querySelector('select').value).filter(Boolean);
            status.textContent=new Set(values).size!==values.length?'同一张图片不能重复选择。':`已选择 ${values.length} / 6 张，修改后请保存。`;
            for(const row of rows){const select=row.querySelector('select'),image=row.querySelector('[data-featured-preview]');image.hidden=!select.value;image.alt=select.selectedOptions[0]?.textContent??'';
                if(select.value){const [product,key]=select.value.split(':');image.src=`/map/shops/${form.dataset.shopId}/discovery/image/${product}`+(key!=='main'?'/'+encodeURIComponent(key):'');}else image.removeAttribute('src');}
        }
        rows.forEach((row,index)=>{
            row.querySelector('select').onchange=paint;
            function move(other){const current=row.querySelector('select'),target=rows[other].querySelector('select'),value=current.value;current.value=target.value;target.value=value;paint();}
            row.querySelector('[data-featured-up]').onclick=()=>{if(index>0)move(index-1);};
            row.querySelector('[data-featured-down]').onclick=()=>{if(index<rows.length-1)move(index+1);};
        });
        form.addEventListener('submit',event=>{const values=rows.map(row=>row.querySelector('select').value).filter(Boolean);if(new Set(values).size!==values.length){event.preventDefault();status.textContent='同一张图片不能重复选择，请调整后保存。';}});
    }
});
