# Build the bundled vendor snapshot from FFXIV Teamcraft's libs/data/src/lib/json
# (shops.json and npcs.json) and xivapi/ffxiv-datamining csv/en (Map and SpecialShop).
# Run from the repository root with the extracted data directory as the argument.
import csv,json,pathlib,re,sys
from collections import Counter
d=pathlib.Path(sys.argv[1])
def read(n):return json.loads((d/(n+'.json')).read_text())
def csvrows(n):return csv.DictReader((d/(n+'.csv')).open(encoding='utf-8-sig'))
maps={int(r['#']):r for r in csvrows('Map')};npcs=read('npcs');sp={int(r['#']):r for r in csvrows('SpecialShop')}
rows={}
for shop in read('shops'):
 sid=shop['id'];sr=sp.get(sid,{})
 gates={}
 for i in [int(match[1]) for key in sr if (match:=re.fullmatch(r'Item\[(\d+)\]\.Quest',key))]:
  item=int(sr.get(f'Item[{i}].Item[0]',0));q=int(sr.get(f'Item[{i}].Quest',0))
  if item:gates[item]=q
 for t in shop['trades']:
  if len(t['items'])!=1 or len(t['currencies'])!=1 or t['items'][0]['amount']!=1:continue
  item=t['items'][0]['id'];c=t['currencies'][0];gate=gates.get(item,0)
  special='infernal' if (sid==1769545 and item==41397 or sid==1770600 and gate==70334) else 'trove-astronomy-2' if c['id']==51751 else ''
  for n in ([1009434] if special=='trove-astronomy-2' else shop['npcs']):
   a=npcs.get(str(n),{});p=a.get('position');festival=a.get('festival')
   if not (special or festival) or not p or p['map'] not in maps:continue
   if special=='infernal' and p['map']!=196:continue
   e=special or 'festival-'+str(festival);k=(e,item)
   if k in rows:continue
   m=maps[p['map']];scale=int(m['SizeFactor'])/100
   def world(axis,off):return round((p[axis]-1)*2048/41-1024/scale-int(m[off]),2)
   rows[k]=dict(Event=e,Item=item,Npc=n,Territory=int(m['TerritoryType']),X=world('x','OffsetX'),Y=round(p.get('z',0)*100,2),Z=world('y','OffsetY'),Currency=c['id'],Cost=c['amount'],Quest=4798 if special=='infernal' else gate%65536,Menu=sr.get('Name',''))
offers=sorted(rows.values(),key=lambda row:(row['Event'],row['Item']))
assert len([o for o in offers if o['Event']=='infernal'])==11
assert all(o['Item']>0 and o['Npc']>0 and o['Territory']>0 and o['Cost']>0 for o in offers)
pathlib.Path('src/event-vendors.json').write_text('[\n'+',\n'.join(json.dumps(row,separators=(',',':'),ensure_ascii=False) for row in offers)+'\n]\n')
