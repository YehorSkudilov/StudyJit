"use client";

import Modal from "@/components/ui/Modal";

import {
  X,
  File,
  Link2,
  AlertCircle,
  Loader2,
  UploadCloud,
  Trash2,
} from "lucide-react";
import { useRef, useState, DragEvent } from "react";

type UploadItem =
  | { type: "file"; key: string; file: File }
  | { type: "youtube"; key: string; url: string };

let added = 0;
/** Tells the items apart: two files may have the same name. */
const newKey = () => `item-${++added}`;

type FileUploadPopupProps = {
  isOpen: boolean;
  onClose: () => void;
  activeFolderId?: string | null;
  onFileUpload: (file: File, onProgress?: (progress: number) => void) => Promise<void>;
  onYouTubeUpload: (url: string, onProgress?: (progress: number) => void) => Promise<void>; // ✅ FIXED: Required + progress callback
};


// lucide-react 1.x dropped brand icons; this is the same YouTube outline it used to ship.
function Youtube({ className }: { className?: string }) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2}
      strokeLinecap="round" strokeLinejoin="round" className={className} aria-hidden="true">
      <path d="M2.5 17a24.12 24.12 0 0 1 0-10 2 2 0 0 1 1.4-1.4 49.56 49.56 0 0 1 16.2 0A2 2 0 0 1 21.5 7a24.12 24.12 0 0 1 0 10 2 2 0 0 1-1.4 1.4 49.55 49.55 0 0 1-16.2 0A2 2 0 0 1 2.5 17" />
      <path d="m10 15 5-3-5-3z" />
    </svg>
  );
}

export default function FileUploadPopup({
  isOpen,
  onClose,
  activeFolderId,
  onFileUpload,
  onYouTubeUpload,
}: FileUploadPopupProps) {
  const [uploadItems, setUploadItems] = useState<UploadItem[]>([]);
  const [isUploading, setIsUploading] = useState(false);
  const [uploadProgress, setUploadProgress] = useState<Record<string, number>>({});
  const [error, setError] = useState<string>("");
  const [isDragging, setIsDragging] = useState(false);
  const [youtubeUrl, setYoutubeUrl] = useState("");
  const chooser = useRef<HTMLInputElement>(null);

  if (!isOpen) return null;

  const reset = () => {
    setUploadItems([]);
    setYoutubeUrl("");
    setUploadProgress({});
    setError("");
  };

  /* ---------------- File Handling ---------------- */
  const addFiles = (files: File[]) => {
    setUploadItems((prev) => [...prev, ...files.map((file) => ({ type: "file" as const, key: newKey(), file }))]);
    setError("");
  };

  const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    addFiles(e.target.files ? Array.from(e.target.files) : []);
    // So the same file can be chosen again after removing it.
    e.target.value = "";
  };

  const handleDrop = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setIsDragging(false);
    // What's being uploaded is settled; files dropped now would be left out.
    if (isUploading) return setError("Wait for this upload to finish, then add more files.");
    addFiles(Array.from(e.dataTransfer.files));
  };

  const handleDragOver = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    if (!isDragging && !isUploading) setIsDragging(true);
  };

  const handleDragLeave = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setIsDragging(false);
  };

  const handleRemoveItem = (key: string) => setUploadItems((prev) => prev.filter((item) => item.key !== key));

  /* ---------------- YouTube Handling ---------------- */
  const handleAddYoutube = () => {
    const trimmed = youtubeUrl.trim();
    if (!trimmed) return setError("Please enter a YouTube URL.");

    const youtubeRegex =
      /^(https?:\/\/)?(www\.)?(youtube\.com|youtu\.be)\/.+$/;
    if (!youtubeRegex.test(trimmed)) {
      return setError("Invalid YouTube link.");
    }

    const alreadyExists = uploadItems.some(
      (i) => i.type === "youtube" && i.url === trimmed
    );
    if (alreadyExists) return setError("This YouTube link is already added.");

    setUploadItems((prev) => [...prev, { type: "youtube", key: newKey(), url: trimmed }]);
    setYoutubeUrl("");
    setError("");
  };

  /* ---------------- Upload Submit ---------------- */
  const handleUploadSubmit = async () => {
    if (uploadItems.length === 0) {
      setError("Please add files or YouTube links first.");
      return;
    }

    setIsUploading(true);
    setError("");

    try {
      for (const item of uploadItems) {
        const onProgress = (progress: number) => setUploadProgress((prev) => ({ ...prev, [item.key]: progress }));
        onProgress(0);
        if (item.type === "file") await onFileUpload(item.file, onProgress);
        else await onYouTubeUpload(item.url, onProgress);
        // Gone from the list once it's up, so trying again after a failure doesn't upload it twice.
        handleRemoveItem(item.key);
      }

      reset();
      onClose();
    } catch (err) {
      setError((err as Error).message || "Upload failed.");
    } finally {
      setIsUploading(false);
    }
  };

  const handleCancel = () => {
    if (isUploading) return;
    reset();
    onClose();
  };

  /* ---------------- UI ---------------- */
  return (
    <Modal isOpen onClose={handleCancel} locked={isUploading} title="Upload files" icon={<UploadCloud className="w-5 h-5" />}>
        {/* File Drop Area */}
        <div
          onDrop={handleDrop}
          onDragOver={handleDragOver}
          onDragLeave={handleDragLeave}
          className={`flex flex-col gap-4 border-2 border-dashed rounded-xl p-5 transition-colors ${
            isDragging
              ? "border-brand bg-brand-soft scale-[1.01]"
              : "border-stroke hover:border-brand/50"
          }`}
        >
          <div className="flex flex-col items-center text-muted text-center gap-2">
            <span className="w-14 h-14 rounded-2xl bg-brand-soft text-brand flex items-center justify-center"><UploadCloud className="w-7 h-7" /></span>
            <p className="text-sm">
              Drag & drop files here or{" "}
              <button
                type="button"
                onClick={() => chooser.current?.click()}
                disabled={isUploading}
                className="text-brand font-semibold hover:underline disabled:opacity-50"
              >
                browse
              </button>
            </p>
            <input
              ref={chooser}
              aria-label="Files to upload"
              type="file"
              multiple
              onChange={handleFileChange}
              disabled={isUploading}
              className="hidden"
            />
          </div>

          {uploadItems.length > 0 && (
            <div className="max-h-[40vh] overflow-y-auto flex flex-col gap-3">
              {uploadItems.map((item) => {
                const progress = uploadProgress[item.key];
                return (
                  <div
                    key={item.key}
                    className="flex items-start gap-3 p-3 bg-surface-2 rounded-xl"
                  >
                    {item.type === "file" ? (
                      <File className="w-6 h-6 text-brand flex-shrink-0" />
                    ) : (
                      <Youtube className="w-6 h-6 text-red-600 flex-shrink-0" />
                    )}
                    <div className="flex flex-col flex-1 min-w-0">
                      <span className="font-medium break-all">
                        {item.type === "file"
                          ? item.file.name
                          : item.url.replace(/^https?:\/\//, "")}
                      </span>
                      <span className="text-sm text-muted">
                        {item.type === "file"
                          ? `${(item.file.size / 1024 / 1024).toFixed(2)} MB`
                          : "YouTube video"}
                      </span>
                      {isUploading && progress !== undefined && (
                        <>
                          <div className="mt-2 w-full bg-stroke rounded-full h-2 overflow-hidden">
                            <div
                              className="bg-gradient-to-r from-brand to-brand-2 h-2 transition-all duration-300 ease-out"
                              style={{ width: `${progress}%` }}
                            />
                          </div>
                          <p className="text-xs text-muted mt-1">
                            {progress.toFixed(1)}% uploaded
                          </p>
                        </>
                      )}
                    </div>
                    {!isUploading && (
                      <button
                        type="button"
                        onClick={() => handleRemoveItem(item.key)}
                        aria-label={`Remove ${item.type === "file" ? item.file.name : item.url}`}
                        className="p-2 -m-2 text-red-500 hover:text-red-700"
                      >
                        <Trash2 className="w-4 h-4" />
                      </button>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </div>

{/* YouTube Link Input (mobile-optimized) */}
<div className="flex flex-col sm:flex-row sm:items-center gap-3">
  <div className="flex items-center gap-2 w-full">
    <Link2 className="w-5 h-5 text-muted shrink-0" />
    <input
      type="url"
      aria-label="YouTube link"
      placeholder="https://www.youtube.com/watch?v=..."
      value={youtubeUrl}
      onChange={(e) => setYoutubeUrl(e.target.value)}
      disabled={isUploading}
      className="input flex-1 py-2 text-sm"
    />
  </div>

  <button
    onClick={handleAddYoutube}
    disabled={isUploading || !youtubeUrl.trim()}
    className="btn w-full sm:w-auto text-white bg-red-600 hover:bg-red-700 px-4 py-2"
  >
    <Youtube className="w-4 h-4" /> <span>Add</span>
  </button>
</div>

        {/* Error Message */}
        {error && (
          <div role="alert" className="flex items-center gap-2 text-red-500 text-sm">
            <AlertCircle className="w-4 h-4 flex-shrink-0" /> {error}
          </div>
        )}

        {/* Upload Button */}
        <button
          onClick={handleUploadSubmit}
          disabled={uploadItems.length === 0 || isUploading}
          className="btn-primary w-full"
        >
          {isUploading ? (
            <>
              <Loader2 className="w-4 h-4 animate-spin" />
              Uploading...
            </>
          ) : (
            "Upload All"
          )}
        </button>
    </Modal>
  );
}
