import sys,re
t=open(sys.argv[1],encoding='utf-8').read()
body='\n'.join(l for l in t.splitlines() if not l.startswith('%') and not l.startswith('---'))
import yaml
d=yaml.safe_load(body)
src=d['MonoBehaviour']['source']
g=open(sys.argv[2],encoding='utf-8').read().strip('\n')
print('match', src==g, len(src), len(g))
