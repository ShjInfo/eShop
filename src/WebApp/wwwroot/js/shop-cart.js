document.addEventListener('click',event=>{
        const button=event.target.closest?.('[data-cart-step]');if(!button||button.disabled)return;
        const form=button.closest('form'),index=button.dataset.cartIndex,input=form?.querySelector(`[name="Input.Quantities[${index}]"]`),submit=form?.querySelector(`[data-cart-update="${index}"]`);
        if(!input||!submit)return;const value=Number(input.value),step=Number(button.dataset.cartStep);
        if(!Number.isInteger(value))return;const next=value+step;if(next<1||next>999)return;
        input.value=String(next);form.requestSubmit(submit);
});
document.addEventListener('keydown',event=>{
    if(event.key!=='Enter'||!(event.target instanceof HTMLInputElement))return;
    const match=/^Input\.Quantities\[(\d+)\]$/.exec(event.target.name);if(!match)return;
    const form=event.target.closest('form'),submit=form?.querySelector(`[data-cart-update="${match[1]}"]`);
    if(submit&&!submit.disabled){event.preventDefault();form.requestSubmit(submit);}
});
