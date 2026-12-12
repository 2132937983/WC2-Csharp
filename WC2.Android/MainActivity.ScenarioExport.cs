using Android.App;
using Android.Content;
using Android.OS;

namespace WC2;

public partial class MainActivity
{
    private const int ScenarioExportRequest=7312;
    private TaskCompletionSource<string> scenarioExportCompletion;
    private byte[] scenarioExportBytes;
    private Task<string> PickScenarioExport(string name,byte[] bytes)
    {
        var completion=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(()=>{
            if(scenarioExportCompletion!=null){completion.TrySetException(new InvalidOperationException("已有文件选择窗口打开"));return;}
            scenarioExportCompletion=completion;scenarioExportBytes=bytes;
            try{
                var intent=new Intent(Intent.ActionCreateDocument);intent.AddCategory(Intent.CategoryOpenable);
                intent.SetType("application/zip");intent.PutExtra(Intent.ExtraTitle,name);
                StartActivityForResult(intent,ScenarioExportRequest);
            }catch(Exception ex){scenarioExportCompletion=null;scenarioExportBytes=null;completion.TrySetException(ex);}
        });
        return completion.Task;
    }
    protected override void OnActivityResult(int requestCode,Result resultCode,Intent data)
    {
        base.OnActivityResult(requestCode,resultCode,data);
        if(HandleMapStorageResult(requestCode,resultCode,data))return;
        if(HandleScenarioStorageResult(requestCode,resultCode,data))return;
        if(requestCode!=ScenarioExportRequest)return;
        var completion=scenarioExportCompletion;var bytes=scenarioExportBytes;
        scenarioExportCompletion=null;scenarioExportBytes=null;
        if(completion==null)return;
        var uri=data?.Data;
        if(resultCode!=Result.Ok||uri==null){completion.TrySetResult(null);return;}
        _=Task.Run(()=>{
            try{
                using(var stream=ContentResolver.OpenOutputStream(uri,"wt")??throw new IOException("无法写入所选文件")){
                    stream.Write(bytes,0,bytes.Length);stream.Flush();
                }
                completion.TrySetResult(uri.ToString());
            }catch(Exception ex){completion.TrySetException(ex);}
        });
    }
    protected override void OnDestroy()
    {
        StopResponsivenessMonitor();
        scenarioExportCompletion?.TrySetResult(null);scenarioExportCompletion=null;scenarioExportBytes=null;
        ScenarioEditor.ScenarioExport.PickDestination=null;
        folderCompletion?.TrySetResult(null);filesCompletion?.TrySetResult(null);
        ScenarioEditor.ScenarioStorage.ChooseFolder=null;ScenarioEditor.ScenarioStorage.ChooseFiles=null;ScenarioEditor.ScenarioStorage.WriteFolder=null;
        mapFolderCompletion?.TrySetResult(null);mapFolderCompletion=null;
        ScenarioEditor.ScenarioStorage.ChooseMapFolder=null;ScenarioEditor.ScenarioStorage.WriteMapTemplates=null;
        base.OnDestroy();
    }
}
