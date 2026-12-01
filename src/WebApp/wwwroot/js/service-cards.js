document.addEventListener('DOMContentLoaded',()=>{
    document.querySelectorAll('[data-public-promotion]').forEach(card=>card.addEventListener('toggle',()=>{
        if(!card.open)return;
        card.querySelectorAll('[data-promotion-image]').forEach(image=>{
            if(!image.src){image.src=image.dataset.promotionImage;image.onerror=()=>image.remove();}
        });
    }));
});
