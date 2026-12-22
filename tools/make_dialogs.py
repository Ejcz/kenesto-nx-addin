# Builds kenesto_tubemat.dlx and kenesto_library.dlx (NX Block UI Styler layouts) from blocks taken
# out of the sample dialogs: group/tree/button/string/enum/selection from the AEC sample, double/toggle from Simcenter.
import copy, xml.etree.ElementTree as ET
# Usage: python make_dialogs.py <AECAssemblyReport.dlx> <Simcenter_AirRegion_Dialog.dlx>
# (two of the sample dialogs that come with NX Open; they aren't in this repository)
import os, sys
AEC, SIM = sys.argv[1], sys.argv[2]
OUT=os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'nx', 'application') + os.sep
aec=ET.parse(AEC).getroot(); sim=ET.parse(SIM).getroot()
def find(root,iid): return [e for e in root.iter('item') if e.get('id')==iid][0]
# templates: the Property wrapper that holds each item (inside a group's Members list)
def wrapper_of(root,iid):
    for p in root.iter('Property'):
        if p.get('type')=='uicomp' and p.get('id')==iid and p.find('item') is not None: return p
    raise Exception(iid)
T={'tree':wrapper_of(aec,'treeListInput'),'button':wrapper_of(aec,'btnInputFillIn'),'string':wrapper_of(aec,'strNamingReport'),
   'enum':wrapper_of(aec,'enumOuputType'),'select':wrapper_of(aec,'selectObjsToComp'),
   'double':wrapper_of(sim,'ScaleFactorSphereRadius'),'toggle':wrapper_of(sim,'SliceThroughCenterPointToggle')}
GROUP=find(aec,'grpTreelistInput')
TEMPLATE_IDS={'tree':'treeListInput','button':'btnInputFillIn','string':'strNamingReport','enum':'enumOuputType',
              'select':'selectObjsToComp','double':'ScaleFactorSphereRadius','toggle':'SliceThroughCenterPointToggle'}

def rename(el,old,new):
    for e in el.iter():
        for k,v in list(e.attrib.items()):
            if v==old: e.set(k,new)
def own(item): return [c for c in item if c.tag=='PropertyList'][0]
def prop(item,pid):
    for p in own(item):
        if p.tag=='Property' and p.get('id')==pid: return p
    return None
def setv(item,pid,val,attr='value'):
    p=prop(item,pid)
    if p is None: return False
    p.set(attr,val); return True

def block(kind,iid,label='',**kw):
    w=copy.deepcopy(T[kind]); rename(w,TEMPLATE_IDS[kind],iid)
    it=w.find('item')
    setv(it,'API Name',iid)
    for a in ('Top','Left','Right','Bottom'):
        p=prop(it,a)
        if p is not None: p.set('target','Default'); p.set('offset','0')
    setv(it,'Translated','False')
    if kind=='select': setv(it,'Label',label)
    else: setv(it,'Title',label)
    if kind=='enum':
        setv(it,'TitleVisibility','True'); setv(it,'PresentationStyle','0','selected')
    if kind=='string':
        setv(it,'PresentationStyle','0','selected'); setv(it,'Width','1','selected')
        if kw.get('readonly'): setv(it,'ReadOnlyString','True')
    if kind=='double':
        setv(it,'MinimumValue','0'); setv(it,'Value','0'); setv(it,'VisibleDecimals',str(kw.get('decimals',2)))
        setv(it,'LimitsVisibility','False')
    if kind=='toggle':
        setv(it,'BalloonTooltipOnText','')
    if kind=='button':
        setv(it,'Icon',''); setv(it,'Tooltip',kw.get('tip',''))
    if kind=='tree':
        setv(it,'Title',''); setv(it,'InitialHeight',str(kw.get('h',200))); setv(it,'InitialWidth',str(kw.get('w',600)))
        setv(it,'MinimumHeight','80'); setv(it,'SortRootNodes','False')
        setv(it,'SelectionMode',str(kw.get('selmode',2)),'selected')
    if kind=='select':
        setv(it,'Many','1','selected'); setv(it,'StepStatus','1','selected')
        setv(it,'MaximumScope','3','selected'); setv(it,'Scope','3','selected'); setv(it,'Cue',kw.get('cue',''))
    return w

def group(gid,title,members,expanded=True):
    g=copy.deepcopy(GROUP); rename(g,'grpTreelistInput',gid)
    setv(g,'API Name',gid); setv(g,'Title',title); setv(g,'Translated','False')
    setv(g,'Expanded','True' if expanded else 'False')
    cont=prop(g,'Members').find('PropertyList')
    for c in list(cont): cont.remove(c)
    for m in members: cont.append(m)
    return g

def dialog(fname,title,groups,nav):
    root=copy.deepcopy(aec)
    for c in [c for c in root if c.tag=='item']: root.remove(c)
    pl=[c for c in root if c.tag=='PropertyList'][0]
    idx=list(root).index(pl)
    for i,g in enumerate(groups): root.insert(idx+i,g)
    for p in pl:
        if p.get('id')=='Title': p.set('value',title)
        if p.get('id')=='NavigationStyle': p.set('selected',str(nav))
        if p.get('id')=='DockPolicy': p.set('selected','0')
    root.set('title',fname); root.set('creator','KenestoNX')
    ET.ElementTree(root).write(OUT+fname,encoding='UTF-8',xml_declaration=True)
    ids=[e.get('id') for e in ET.parse(OUT+fname).getroot().iter('item')]
    assert len(ids)==len(set(ids)), 'duplicate ids'
    print(fname, ids)

# ---------------- Tube Materials (OK / Cancel)
dialog('kenesto_tubemat.dlx','Kenesto Tube Materials',[
  group('grpDefaults','Default material per assembly (sub-assemblies inherit it)',[
     block('tree','treeDefaults',h=150,w=660,selmode=1)]),
  group('grpTubes','Tubes',[
     block('select','selTubes','Select Tubes',cue='Select tubes to change'),
     block('enum','enumSetMat','Material for selected tubes'),
     block('button','btnSetMat','Set Selected Tubes',tip='Give the tubes selected in the graphics window or in the list below this material'),
     block('tree','treeTubes',h=300,w=720,selmode=2)]),
], 0)

# ---------------- Add to Library (OK / Cancel)
dialog('kenesto_library.dlx','Kenesto Add to Library',[
  group('grpPart','Part',[
     block('enum','enumCategory','Category'), block('enum','enumMaterial','Material'),
     block('enum','enumType','Type'), block('enum','enumOutlets','Outlets'),
     block('string','strName','Name'), block('string','strSize','Size')]),
  group('grpPorts','Ports (type, gender, dash = n/16 in)',[ block('tree','treePorts',h=165,w=560,selmode=1)]),
  group('grpVendor','Vendor',[
     block('enum','enumVendor','Vendor'), block('string','strMPN','Part Number'),
     block('enum','enumAltVendor','Alternate Vendor'), block('string','strAltMPN','Alternate Part Number'),
     block('string','strDesc','Description'), block('string','strLink','Link')]),
  group('grpPrice','Price and Mass',[
     block('double','dblPrice','Price',decimals=2), block('enum','enumPriceUnit','Price Per'),
     block('double','dblMass','Asserted Mass',decimals=4), block('enum','enumMassUnit','Mass Unit'),
     block('string','strNotes','Notes')]),
  group('grpResult','Result',[
     block('string','strFileName','File Name',readonly=True), block('string','strFolder','Saved To',readonly=True),
     block('string','strCheck','Check',readonly=True)]),
  group('grpCustom','Customize',[
     block('toggle','togCustomName','Use My Own File Name'), block('string','strCustomName','Own File Name'),
     block('enum','enumListKind','Add to List'), block('string','strCode','Code'), block('string','strCodeName','Full Name'),
     block('button','btnAddCode','Add to List',tip='Adds the code to the list for everyone using this computer (Kenesto > Settings)'),
     block('button','btnRemoveCode','Remove From List',tip='Removes a code you added (built-in codes stay)')], expanded=False),
], 0)
