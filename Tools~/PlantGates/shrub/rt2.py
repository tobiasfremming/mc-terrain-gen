import sys
t=open(sys.argv[1],encoding='utf-8').read()
body='\n'.join(l for l in t.splitlines() if not l.startswith('%') and not l.startswith('---'))
import yaml, difflib
src=yaml.safe_load(body)['MonoBehaviour']['source']
g=open(sys.argv[2],encoding='utf-8').read().strip('\n')
for i,(a,b) in enumerate(zip(src.splitlines(), g.splitlines())):
    if a!=b: print(i, repr(a)); print(i, repr(b)); break
print(len(src.splitlines()), len(g.splitlines()))
