"""PanGen 1.2 custom output folder tests (fakes; no GPU claim)."""
import base64, io, json, os, sys, tempfile, threading, unittest, zipfile
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "app"))
from PIL import Image
import wallpaper_app as w
ROOT = Path(__file__).resolve().parents[1]

def png(path, colour=(10,20,30)):
    path.parent.mkdir(parents=True, exist_ok=True)
    Image.new("RGB",(24,18),colour).save(path); return path

class OutputFolderTests(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.root=Path(self.tmp.name); self.data=self.root/"app-data"
        self.default=self.root/"output"; self.custom=self.root/"My PanGen images é"
        for name,val in (("OUTPUT_DIR",self.default),("APP_DATA_DIR",self.data)):
            old=getattr(w,name); setattr(w,name,val); self.addCleanup(setattr,w,name,old)
    def history(self, entries):
        self.data.mkdir(parents=True,exist_ok=True)
        (self.data/"history.json").write_text(json.dumps(entries))
    def test_default_change_persist_reset_unicode(self):
        self.assertEqual(w.VERSION,"1.7-beta.1")
        state=w.output_folder_state(); self.assertTrue(state["is_default"]); self.assertTrue(self.default.is_dir())
        state=w.set_output_folder(str(self.custom))
        self.assertTrue(self.custom.is_dir()); self.assertFalse(state["is_default"])
        self.assertEqual(w.output_folder_state()["path"],str(self.custom.resolve()))
        self.assertEqual(json.loads((self.data/"output-folder.json").read_text())["path"],str(self.custom.resolve()))
        self.assertTrue(w.set_output_folder(reset=True)["is_default"])
        self.assertFalse((self.data/"output-folder.json").exists())
    def test_missing_unwritable_file_and_relative(self):
        w.set_output_folder(str(self.custom)); self.custom.rmdir()
        state=w.output_folder_state(); self.assertFalse(state["available"]); self.assertIn("missing",state["error"])
        with self.assertRaises(ValueError): w.require_output_folder()
        self.assertFalse(self.custom.exists())  # never silently recreated
        f=self.root/"a file"; f.write_text("x")
        with self.assertRaises(ValueError): w.set_output_folder(str(f))
        with self.assertRaises(ValueError): w.set_output_folder("relative/path")
        locked=self.root/"locked"; locked.mkdir(); locked.chmod(0o500)
        self.addCleanup(locked.chmod,0o700)
        if os.access(locked,os.W_OK) and os.geteuid()!=0: self.skipTest("chmod not enforced")
        if os.geteuid()!=0:
            with self.assertRaises(ValueError): w.set_output_folder(str(locked))
    def test_worker_custom_sidecar_history_and_collision(self):
        png(self.default/"old.png")
        self.history([{"id":"old","file":"old.png","version":"1.1"}])
        w.set_output_folder(str(self.custom))
        buf=io.BytesIO(); Image.new("RGB",(20,20),"white").save(buf,"PNG")
        job="bg12"; w.JOBS[job]={"status":"running","results":[]}; w.CANCEL_EVENTS[job]=threading.Event()
        self.addCleanup(w.JOBS.pop,job,None); self.addCleanup(w.CANCEL_EVENTS.pop,job,None)
        w._background_worker(job,{"image_base64":base64.b64encode(buf.getvalue()).decode(),
            "background_method":"solid","source_name":"logo.png"})
        self.assertEqual(w.JOBS[job]["status"],"done",w.JOBS[job])
        result=w.JOBS[job]["results"][0]
        self.assertTrue((self.custom/result["file"]).is_file())
        sidecar=json.loads(w._sidecar_file(result["result_id"]).read_text())
        self.assertEqual(sidecar["version"],"1.7-beta.1"); self.assertEqual(sidecar["output_dir"],str(self.custom.resolve()))
        entries=w.load_history(); self.assertEqual(entries[0]["output_dir"],str(self.custom.resolve()))
        self.assertTrue(entries[0]["exists"]); self.assertTrue(entries[1]["exists"])
        self.assertEqual(entries[1]["output_dir"],str(self.default)); self.assertEqual(entries[1]["version"],"1.1")
        # A name History knows in the old folder is never reused in the new one.
        self.assertEqual(w.unique_output_name("old.png",self.custom,avoid_names=("old.png",)),"old-2.png")
        self.assertEqual(w.safe_output_files(["old.png"])[0],(self.default/"old.png").resolve())
        self.assertEqual(w.safe_output_files([result["file"]])[0].parent,self.custom.resolve())
        self.assertIsNotNone(w.output_thumbnail("old.png")); self.assertIsNotNone(w.output_thumbnail(result["file"]))
        # Batch ZIP across folders
        dest=self.root/"batch.zip"; included=w.write_batch_zip(["old.png",result["file"]],dest)
        self.assertIn("old.png",included); self.assertIn(result["file"],included)
        with zipfile.ZipFile(dest) as z: self.assertIsNone(z.testzip())
    def test_delete_exact_old_and_new_and_traversal(self):
        w.set_output_folder(str(self.custom))
        png(self.default/"old.png"); (self.default/"old.png.json").write_text("{}")
        png(self.custom/"new.png"); (self.custom/"new.png.json").write_text("{}")
        png(self.custom/"keep.png"); png(self.default/"new.png")  # same name, wrong folder: must survive
        self.history([{"id":"n","file":"new.png","output_dir":str(self.custom)},
                      {"id":"o","file":"old.png"}])
        self.assertTrue(w.delete_result("new.png","n")["deleted_file"])
        self.assertFalse((self.custom/"new.png").exists()); self.assertTrue((self.default/"new.png").exists())
        self.assertTrue((self.custom/"keep.png").exists())
        self.assertTrue(w.delete_result("old.png","o")["deleted_file"])
        with self.assertRaises(ValueError): w.delete_result("../keep.png")
        self.assertEqual(w.safe_output_files(["../keep.png","/etc/passwd.png"]),[])
    def test_docs_installer_uninstaller(self):
        changelog=(ROOT/"CHANGELOG.md").read_text()
        self.assertIn("## 1.2 — Choose your output folder",changelog)
        for name in ("Dal"+"ton","Gro"+"ves"): self.assertNotIn(name,changelog)
        self.assertIn("never deleted by the uninstaller",(ROOT/"windows/Uninstaller.cs").read_text())
        installer=(ROOT/"windows/Installer.cs").read_text()
        self.assertNotIn("output-folder.json",installer)  # update never touches the setting
        self.assertIn('Version = "1.7-beta.1"',(ROOT/"windows/Logic.cs").read_text())
        self.assertIn("1.7.0.0",(ROOT/"windows/LocalGenerator.csproj").read_text())
        src=(ROOT/"app/wallpaper_app.py").read_text()
        self.assertEqual(src.count("require_output_folder()"),8)  # 7 workers + output_folder()
        self.assertIn("_active_generation_jobs()",src)
if __name__=="__main__": unittest.main()
