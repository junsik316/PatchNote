import json, pathlib, uuid, hashlib
from PIL import Image
from pathlib import Path
out=Path('work/Assets/Resources/PatchNoteArt/Enemies')
# Exact downloaded PNG frames repacked into a predictable six-row atlas.
# Source frame boundaries are the original pack's 64x64 or 48x32 cells.
# No interpolation, repainting or AI-generated sprite content.
skins={
 'Chaser': ('Canines','Canine_Brown_',48,32,['Idle','Run','Attack','Hit','Death','Attack'],True),
 'Charger': ('Canines','Canine_Black_',48,32,['Idle','Run','Attack','Hit','Death','Attack'],True),
 'Guardian': ('Crab','Crab_',64,64,['Idle','Run','AttackA','Hit','Death','Ability'],False),
 'Skirmisher': ('Bat','Bat_',64,64,['Fly','Fly','Attack','Hit','Death','Attack'],False),
 'Armored': ('Golem/Armored','Golem_Armor_',64,64,['Idle','Run','AttackA','Hit','../No Armor/Golem_DeathB','Ability'],False),
 'Caster': ('Golem/No Armor','Golem_',64,64,['IdleA','Run','AttackA','HitA','DeathA','AttackB'],False),
 'Healer': ('Slime','Slime_Spiked_',64,64,['Idle','Run','Ability','Hit','Death','Ability'],False),
 'Summoner': ('Skull','Bones_SingleSkull_',64,64,['Idle','Fly','Fly','Hit','Death','Fly'],False),
}
manifest={}
for name,(folder,prefix,fw,fh,clips,faceleft) in skins.items():
 atlas=Image.new('RGBA',(1024,384))
 counts=[];bounds=None; provenance=[]
 for row,clip in enumerate(clips):
  rel=Path(folder)/((prefix+clip+'.png') if '/' not in clip else (clip+'.png'))
  src=Image.open(Path('enemies')/rel).convert('RGBA')
  assert src.width%fw==0 and src.height%fh==0,(rel,src.size,fw,fh)
  frames=[]
  for j in range(src.height//fh):
   for i in range(src.width//fw):
    frame=src.crop((i*fw,j*fh,(i+1)*fw,(j+1)*fh))
    if frame.getchannel('A').getbbox(): frames.append(frame)
  assert 0<len(frames)<=16,(name,clip,len(frames))
  counts.append(len(frames));provenance.append(str(rel))
  for col,f in enumerate(frames):
   offset=((64-fw)//2,(64-fh)//2)
   atlas.paste(f,(64*col+offset[0],64*row+offset[1]))
   if row==0:
    b=f.getchannel('A').getbbox();b=(b[0]+offset[0],b[1]+offset[1],b[2]+offset[0],b[3]+offset[1])
    if bounds is None: bounds=b
    else: bounds=(min(bounds[0],b[0]),min(bounds[1],b[1]),max(bounds[2],b[2]),max(bounds[3],b[3]))
 assert bounds
 atlas.save(out/(name+'.png'))
 obj={'counts':counts,'idleWidth':bounds[2]-bounds[0],'idleHeight':bounds[3]-bounds[1],
      'footY':bounds[3],'pivotX':(bounds[0]+bounds[2])/2,'facesLeft':faceleft}
 manifest[name]={'definition':obj,'sources':provenance}
 (out/(name+'Clips.json')).write_text(json.dumps(obj)+'\n')
 print(name, obj)
Path('work/docs/ENEMY_ART_SOURCES.json').write_text(json.dumps(manifest,indent=2)+'\n')
