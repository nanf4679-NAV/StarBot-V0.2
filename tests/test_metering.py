from dataclasses import replace
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

from configuration import ConnectionSettings, refresh_roles
from connectors import codex_chat
from engine import Store, Workbench, read_roles
import metering

DEFAULTS = Path(__file__).resolve().parents[1] / 'roles.json'


class MeterTests(unittest.TestCase):
    def test_cache_ratio_uses_tokens_and_preserves_unreported_fields(self):
        samples = []
        for prompt, hits in ((10,0),(90,80)):
            with metering.capture() as s:
                metering.api_report({'model':'one','usage':{'prompt_tokens':prompt,'completion_tokens':2,
                                    'prompt_tokens_details':{'cached_tokens':hits}}})
                samples.append(dict(s,role='builder'))
        complete = metering.summarize(samples)
        self.assertEqual(complete['hit_rate'],80)
        self.assertNotIn('cached_output',complete['metrics'])
        self.assertEqual(samples[0]['read'],0)
        partial = metering.summarize(samples+[{'role':'writer'}])
        self.assertIsNone(partial['hit_rate'])
        self.assertEqual(partial['metrics']['input'],{'value':100,'partial':True})
        self.assertEqual(complete['models'],[{'role':'builder','model':'one'}])

    def test_acp_distinguishes_context_and_ambiguous_cache_totals(self):
        with metering.capture() as s:
            metering.acp_report({'size':2000,'used':300})
            self.assertEqual(s,{})
            metering.acp_report({'inputTokens':40,'outputTokens':8,'cachedReadTokens':100,'cachedWriteTokens':10,'totalTokens':158})
            self.assertEqual(s,{'input':40,'output':8,'read':100,'write':10})
            self.assertIsNone(metering.summarize([dict(s,role='lead')])['hit_rate'])

    def test_codex_uses_latest_ephemeral_thread_total_and_reroute(self):
        role=read_roles(DEFAULTS)['builder']
        def request(method,params,**args):
            if method=='thread/start':
                return {'thread':{'id':'t'},'model':'model-one'}
            if method=='turn/start':
                watch=args['on_update']
                for value in (40,100):
                    watch({'method':'thread/tokenUsage/updated','params':{'threadId':'t','tokenUsage':{
                        'last':{'inputTokens':10},'total':{'inputTokens':value,'cachedInputTokens':20,'outputTokens':8}}}})
                watch({'method':'model/rerouted','params':{'threadId':'t','toModel':'model-two'}})
                watch({'method':'item/completed','params':{'threadId':'t','item':{'type':'agentMessage','text':'ok'}}})
                watch({'method':'turn/completed','params':{'threadId':'t','turn':{'status':'completed'}}})
            return {}
        with patch('connectors.CodexServer') as factory, metering.capture() as counts:
            factory.return_value.request.side_effect=request
            self.assertEqual(codex_chat(role,[{'role':'user','content':'hi'}]),'ok')
            self.assertEqual((counts['input'],counts['read'],counts['model']),(100,20,'model-two'))

    def test_upgrade_only_once_and_tune_applies_after_current_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder=Path(tmp); cfg=folder/'roles.json'
            previous=json.loads(DEFAULTS.read_text('utf-8'))[:4]
            previous[1]['model']='gemini-4-carbon'
            previous[2]['model']=None
            previous[3]['model']='my-custom-model'
            cfg.write_text(json.dumps(previous),'utf-8')
            refresh_roles(cfg,DEFAULTS)
            roles=read_roles(cfg)
            self.assertEqual(roles['research'].model,'gemini-4-hydrogen')
            self.assertEqual(roles['verifier'].model,'my-custom-model')
            self.assertIn('planner',roles)
            settings=ConnectionSettings(cfg,folder)
            entered=threading.Event(); resume=threading.Event()
            def provider(role,phase,*_):
                if phase=='plan':
                    entered.set();resume.wait(4)
                    return json.dumps({'research':'查资料','builder':'做实现'})
                metering.reported_model(role.model)
                metering.record(input=10,read=2,rate_base=10,output=3)
                return 'ok'
            store=Store(folder/'db')
            app=Workbench(store,roles,provider)
            job=app.start({'mode':'swarm','prompt':'验证','runtime':'configured','local':False})
            self.assertTrue(entered.wait(3))
            try:
                with patch.object(settings.catalog,'choices',return_value=[{'id':'new-worker','label':'New','levels':['high']}]):
                    settings.tune(app,dict(id='builder',provider='codex',model='new-worker',thinking='high',
                                  previous_model=roles['builder'].model,previous_thinking=roles['builder'].thinking))
            finally:
                resume.set()
            for _ in range(250):
                run=store.get(job)
                if run['status']!='running':break
                time.sleep(.02)
            self.assertIn({'role':'builder','model':'gpt-6.2-sol'},run['usage']['models'])
            self.assertEqual(app.roles['builder'].model,'new-worker')
            refresh_roles(cfg,DEFAULTS)
            self.assertEqual(read_roles(cfg)['builder'].model,'new-worker')
            self.assertEqual(Store(folder/'db').get(job)['usage'],run['usage'])
