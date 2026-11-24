from pathlib import Path
import re,json,xml.etree.ElementTree as E
folder=Path('src/ClientApp/Views');nodes={}
for p in folder.rglob('*.cs'):
    text=p.read_text(encoding='utf-8-sig')
    for name,parent in re.findall(r'class\s+(\w+)\s*:\s*([\w.]+)',text):
        row=nodes.setdefault(name,dict(parent=parent.split('.')[-1],files=[]));row['files'].append(p.as_posix())
for p in folder.rglob('*.xaml'):
    root=E.parse(p).getroot();name=root.get('{http://schemas.microsoft.com/winfx/2009/xaml}Class')
    if not name:continue
    name=name.split('.')[-1];parent=root.tag.split('}')[-1].split(':')[-1]
    row=nodes.setdefault(name,dict(parent=parent,files=[]));row['files'].append(p.as_posix())
def chain(name):
    seen=[]
    while name not in seen:
        seen.append(name)
        if name=='ContentPage':return seen
        if name not in nodes:return []
        name=nodes[name]['parent']
    return []
rows=[]
for name,row in sorted(nodes.items()):
    ancestry=chain(name)
    if not ancestry or name=='ContentPageBase':continue
    sources='\n'.join(Path(p).read_text(encoding='utf-8-sig') for ancestor in ancestry for p in nodes.get(ancestor,{}).get('files',[]))
    if any('/Development/' in p for p in row['files']):policy='development-only'
    elif name in ['LoginView','RegistrationView']:policy='unchanged-authentication'
    elif name in ['BasketPreviewPage','MessagePreviewPage','RegionPickerPage','ShopCategorySelectionView']:policy='transient-dialog'
    elif 'CatalogItemView' in ancestry:policy='fixed-product-context-inline-header'
    elif 'AdminNavigationHost' in sources:policy='workspace-owned-context-header'
    else:policy='default-context-header'
    rows.append(dict(page=name,parent=row['parent'],files=row['files'],policy=policy))
out=Path('artifacts/context-header');out.mkdir(exist_ok=True)
(out/'page-inventory.json').write_text(json.dumps(dict(note='Static page-class inventory; runtime modal and collapsed state are handled by PageContextHeader. Not a claim of visual validation for every route.',pages=rows),ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
from collections import Counter
print(json.dumps(dict(total=len(rows),policies=Counter(row['policy'] for row in rows)),ensure_ascii=False))
print('Default pages:',', '.join(row['page'] for row in rows if row['policy']=='default-context-header'))
