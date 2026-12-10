"""Build the pure native Android Starry Cosmos tablet APK (zero bundled web HTML/CSS/JS)."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile

root = Path(__file__).resolve().parent
p = argparse.ArgumentParser()
p.add_argument('--build-tools', type=Path, required=True)
p.add_argument('--android-jar', type=Path, required=True)
p.add_argument('--keystore', type=Path, required=True)
p.add_argument('--d8', type=Path, help='Optional standalone R8/D8 jar for older SDKs on modern JDKs')
p.add_argument('--alias', default='agy')
p.add_argument('--output', type=Path, required=True)
args = p.parse_args()
tools = args.build_tools.resolve()
android = args.android_jar.resolve()


def run(*parts):
    subprocess.run([str(x) for x in parts], check=True)


if not os.environ.get('AGY_ANDROID_SIGNING_PASSWORD'):
    p.error('请通过 AGY_ANDROID_SIGNING_PASSWORD 环境变量提供签名密码。')

with tempfile.TemporaryDirectory(prefix='agy-apk-') as scratch:
    tmp = Path(scratch)
    classes = tmp / 'classes'
    classes.mkdir()
    run(tools / 'aapt.exe', 'package', '-f', '-M', root / 'AndroidManifest.xml', '-S', root / 'res',
        '-I', android, '-F', tmp / 'app.apk')
    boot = os.pathsep.join(map(str, (tools / 'core-lambda-stubs.jar', android)))
    run('javac', '-encoding', 'UTF-8', '-source', '8', '-target', '8', '-bootclasspath', boot, '-d', classes,
        *sorted((root / 'src').rglob('*.java')))
    with zipfile.ZipFile(tmp / 'classes.jar', 'w') as z:
        for f in classes.rglob('*.class'):
            z.write(f, f.relative_to(classes))
    run('java', '-Xmx384m', '-cp', args.d8 or tools / 'lib/d8.jar', 'com.android.tools.r8.D8', '--release', '--min-api', '26',
        '--lib', android, '--output', tmp, tmp / 'classes.jar')
    with zipfile.ZipFile(tmp / 'app.apk', 'a') as z:
        z.write(tmp / 'classes.dex', 'classes.dex', zipfile.ZIP_DEFLATED)
    run(tools / 'zipalign.exe', '-f', '4', tmp / 'app.apk', tmp / 'aligned.apk')
    signer = tools / 'lib/apksigner.jar'
    run('java', '-jar', signer, 'sign', '--ks', args.keystore.resolve(), '--ks-key-alias', args.alias,
        '--ks-pass', 'env:AGY_ANDROID_SIGNING_PASSWORD', '--out', tmp / 'signed.apk', tmp / 'aligned.apk')
    run('java', '-jar', signer, 'verify', '--verbose', tmp / 'signed.apk')
    args.output.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(tmp / 'signed.apk', args.output)
