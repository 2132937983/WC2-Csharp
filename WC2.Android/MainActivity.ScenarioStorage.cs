using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using WC2.ScenarioEditor;

namespace WC2;

public partial class MainActivity
{
    private const int ScenarioFolderRequest=7313,ScenarioOpenRequest=7314;
    private TaskCompletionSource<string> folderCompletion;
    private TaskCompletionSource<ScenarioInputFile[]> filesCompletion;
    private string scenarioFolder;
    private void ConfigureScenarioStorage()
    {
        scenarioFolder=GetPreferences(FileCreationMode.Private).GetString("scenario-folder",null);
        ScenarioStorage.FolderLabel=scenarioFolder==null?null:Android.Net.Uri.Parse(scenarioFolder).LastPathSegment;
        ScenarioStorage.ChooseFolder=ChooseScenarioFolder;
        ScenarioStorage.WriteFolder=WriteScenarioFolder;
        ScenarioStorage.ChooseFiles=ChooseScenarioFiles;
        ScenarioStorage.ChooseMapFolder=ReadMapDirectory;
        ScenarioStorage.WriteMapTemplates=WriteMapTemplateDirectory;
    }
    private Task<string> ChooseScenarioFolder()
    {
        var completion=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(()=>{
            if(folderCompletion!=null){completion.TrySetException(new InvalidOperationException("文件夹选择器已经打开"));return;}
            folderCompletion=completion;
            try{
                var intent=new Intent(Intent.ActionOpenDocumentTree);
                intent.AddFlags(ActivityFlags.GrantReadUriPermission|ActivityFlags.GrantWriteUriPermission|ActivityFlags.GrantPersistableUriPermission|ActivityFlags.GrantPrefixUriPermission);
                StartActivityForResult(intent,ScenarioFolderRequest);
            }catch(Exception ex){folderCompletion=null;completion.TrySetException(ex);}
        });return completion.Task;
    }
    private Task<ScenarioInputFile[]> ChooseScenarioFiles()
    {
        var completion=new TaskCompletionSource<ScenarioInputFile[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(()=>{
            if(filesCompletion!=null){completion.TrySetException(new InvalidOperationException("文件选择器已经打开"));return;}
            filesCompletion=completion;
            try{
                var intent=new Intent(Intent.ActionOpenDocument);intent.AddCategory(Intent.CategoryOpenable);intent.SetType("*/*");
                intent.PutExtra(Intent.ExtraAllowMultiple,true);intent.AddFlags(ActivityFlags.GrantReadUriPermission);
                StartActivityForResult(intent,ScenarioOpenRequest);
            }catch(Exception ex){filesCompletion=null;completion.TrySetException(ex);}
        });return completion.Task;
    }
    private bool FolderAuthorized()=>scenarioFolder!=null&&ContentResolver.PersistedUriPermissions.Any(p=>p.Uri.ToString()==scenarioFolder&&p.IsReadPermission&&p.IsWritePermission);
    private async Task<string> WriteScenarioFolder(IReadOnlyDictionary<string,byte[]> files)
    {
        if(!FolderAuthorized()){
            string folder=await ChooseScenarioFolder();if(folder==null)return null;
        }
        try{return await Task.Run(()=>{
            var tree=Android.Net.Uri.Parse(scenarioFolder);string root=DocumentsContract.GetTreeDocumentId(tree);
            foreach(var file in files){
                string parent=root;var parts=file.Key.Split('/');
                for(int i=0;i<parts.Length;i++){
                    bool directory=i<parts.Length-1;string name=parts[i];
                    var children=DocumentsContract.BuildChildDocumentsUriUsingTree(tree,parent);string id=null;
                    using(var cursor=ContentResolver.Query(children,new[]{DocumentsContract.Document.ColumnDocumentId,DocumentsContract.Document.ColumnDisplayName},null,null,null))
                        while(cursor!=null&&cursor.MoveToNext())if(cursor.GetString(1)==name){id=cursor.GetString(0);break;}
                    var uri=id==null?DocumentsContract.CreateDocument(ContentResolver,DocumentsContract.BuildDocumentUriUsingTree(tree,parent),directory?DocumentsContract.Document.MimeTypeDir:name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)?"application/xml":"application/octet-stream",name):DocumentsContract.BuildDocumentUriUsingTree(tree,id);
                    if(uri==null)throw new IOException("无法创建 "+name);
                    if(directory)parent=DocumentsContract.GetDocumentId(uri);
                    else {using var stream=ContentResolver.OpenOutputStream(uri,"wt")??throw new IOException("无法写入 "+name);stream.Write(file.Value,0,file.Value.Length);}
                }
            }
            return ScenarioStorage.FolderLabel;
        });}catch(Java.Lang.SecurityException){scenarioFolder=null;ScenarioStorage.FolderLabel=null;throw new UnauthorizedAccessException("保存目录授权已失效，请重新选择保存目录后重试。");}
    }
    private bool HandleScenarioStorageResult(int requestCode,Result resultCode,Intent data)
    {
        if(requestCode==ScenarioFolderRequest){
            var completion=folderCompletion;folderCompletion=null;if(completion==null)return true;
            if(resultCode!=Result.Ok||data?.Data==null){completion.TrySetResult(null);return true;}
            try{
                var uri=data.Data;var flags=data.Flags&(ActivityFlags.GrantReadUriPermission|ActivityFlags.GrantWriteUriPermission);
                if((flags&ActivityFlags.GrantReadUriPermission)==0||(flags&ActivityFlags.GrantWriteUriPermission)==0)throw new UnauthorizedAccessException("所选文件夹没有读写授权，请重新选择可写文件夹。");
                ContentResolver.TakePersistableUriPermission(uri,flags);scenarioFolder=uri.ToString();
                GetPreferences(FileCreationMode.Private).Edit().PutString("scenario-folder",scenarioFolder).Apply();
                ScenarioStorage.FolderLabel=uri.LastPathSegment;completion.TrySetResult(ScenarioStorage.FolderLabel);
            }catch(Exception ex){completion.TrySetException(ex);}return true;
        }
        if(requestCode!=ScenarioOpenRequest)return false;
        var pending=filesCompletion;filesCompletion=null;if(pending==null)return true;
        if(resultCode!=Result.Ok){pending.TrySetResult(null);return true;}
        var uris=new List<Android.Net.Uri>();if(data?.ClipData is {} clip)for(int i=0;i<clip.ItemCount;i++)uris.Add(clip.GetItemAt(i).Uri);
        else if(data?.Data!=null)uris.Add(data.Data);
        _=Task.Run(()=>{
            try{
                long total=0;var result=new List<ScenarioInputFile>();
                foreach(var uri in uris){
                    string name=null;using(var cursor=ContentResolver.Query(uri,new[]{IOpenableColumns.DisplayName},null,null,null))if(cursor?.MoveToFirst()==true)name=cursor.GetString(0);
                    if(string.IsNullOrEmpty(name))throw new IOException("无法读取所选文件名");
                    using var input=ContentResolver.OpenInputStream(uri)??throw new UnauthorizedAccessException("无法读取文件，请重新选择并授权。");
                    using var output=new MemoryStream();var buffer=new byte[65536];int read;
                    while((read=input.Read(buffer,0,buffer.Length))>0){total+=read;if(total>256L*1024*1024)throw new IOException("所选文件过大");output.Write(buffer,0,read);}
                    result.Add(new(name,output.ToArray()));
                }
                pending.TrySetResult(result.ToArray());
            }catch(Java.Lang.SecurityException){pending.TrySetException(new UnauthorizedAccessException("文件读取授权已失效，请重新选择文件并授权。"));}
            catch(Exception ex){pending.TrySetException(ex);}
        });return true;
    }
}
