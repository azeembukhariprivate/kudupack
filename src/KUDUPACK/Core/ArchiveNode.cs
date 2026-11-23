// One file or folder inside an open archive, as shown in the folder tree and the file list.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Kudupack.Core
{
    /// <summary>A file or folder inside an archive.</summary>
    public sealed class ArchiveNode : INotifyPropertyChanged
    {
        /// <summary>Whether the folder is open in the tree.</summary>
        private bool _isExpanded;
        /// <summary>Whether the folder is chosen in the tree.</summary>
        private bool _isSelected;

        /// <summary>The file's or folder's own name (not its whole path).</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Path inside the archive, using backslashes, e.g. "src\assets\logo.png".</summary>
        public string FullPath { get; set; } = string.Empty;

        /// <summary>True for a folder.</summary>
        public bool IsFolder { get; set; }
        /// <summary>True for a file.</summary>
        public bool IsFile => !IsFolder;
        /// <summary>The file's size when unpacked, in bytes.</summary>
        public ulong Size { get; set; }
        /// <summary>When the file was last changed, as the archive says.</summary>
        public DateTime Modified { get; set; }
        /// <summary>True when the file is locked with a password.</summary>
        public bool Encrypted { get; set; }

        /// <summary>Index in the archive, or -1 for folders that have no entry of their own.</summary>
        public int Index { get; set; } = -1;

        /// <summary>The folder it's in (null for the top).</summary>
        public ArchiveNode Parent { get; set; }
        /// <summary>A folder's files and folders.</summary>
        public List<ArchiveNode> Children { get; } = new List<ArchiveNode>();
        /// <summary>A folder's folders only, for the folder tree.</summary>
        public ObservableCollection<ArchiveNode> SubFolders { get; } = new ObservableCollection<ArchiveNode>();

        /// <summary>The size in words for the list ("2.4 MB"); empty for folders.</summary>
        public string SizeText => IsFolder ? string.Empty : Paths.FormatSize(Size);

        /// <summary>When it was changed, for the list (empty when the archive doesn't say).</summary>
        public string ModifiedText => Modified <= new DateTime(1981, 1, 1) ? string.Empty : Modified.ToString("g");

        public string TypeText
        {
            get
            {
                if (IsFolder) return "Folder";
                var ext = Path.GetExtension(Name);
                return string.IsNullOrEmpty(ext) ? "File" : ext.TrimStart('.').ToUpperInvariant() + " file";
            }
        }

        public bool IsExpanded
        {
            get => _isExpanded;
            set { if (_isExpanded != value) { _isExpanded = value; OnChanged(); } }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set { if (_isSelected != value) { _isSelected = value; OnChanged(); } }
        }

        /// <summary>Every file in this folder and in the folders inside it.</summary>
        public IEnumerable<ArchiveNode> AllFilesBelow()
        {
            foreach (var child in Children)
            {
                if (child.IsFolder)
                {
                    foreach (var f in child.AllFilesBelow()) yield return f;
                }
                else
                {
                    yield return child;
                }
            }
        }

        /// <summary>All archive indexes this node covers (itself plus everything below a folder).</summary>
        public void CollectIndexes(ICollection<int> into)
        {
            if (Index >= 0) into.Add(Index);
            foreach (var child in Children) child.CollectIndexes(into);
        }

        /// <summary>Puts the folder's contents in order: folders first, then by name.</summary>
        public void SortChildren()
        {
            Children.Sort((a, b) =>
                a.IsFolder != b.IsFolder
                    ? (a.IsFolder ? -1 : 1)
                    : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            var folders = new List<ArchiveNode>(SubFolders);
            folders.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            SubFolders.Clear();
            foreach (var f in folders) SubFolders.Add(f);

            foreach (var f in folders) f.SortChildren();
        }

        /// <summary>Lets the folder tree know when a folder is opened or chosen.</summary>
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Tells the folder tree that a property changed.</summary>
        private void OnChanged([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
