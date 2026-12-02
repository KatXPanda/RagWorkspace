# 📄 RagWorkSpace

A multi-user Retrieval-Augmented Generation (RAG) document workspace built with **ASP.NET Core MVC (.NET 10)**, **Microsoft Semantic Kernel**, **Entity Framework Core**, and **Google Gemini**. Users can upload PDF and TXT documents, organize shared workspaces with role-based access control, and run grounded Q&A chats backed by vector similarity search and page-level citations.

---

## ✨ Features

- 📥 **Document Ingestion & Chunking:** Upload `.pdf` and `.txt` files (up to 10 MB). Extracts text using **PdfPig**, splits content into 500-token chunks with a 50-token overlap, preserves page numbers, and generates embeddings via `gemini-embedding-001`.
- 💬 **Grounded RAG Chat:** Retrieves top-matching document chunks using cosine similarity and answers user questions strictly grounded in workspace sources with inline page citations.
- 🔐 **Workspaces & Role-Based Access Control (RBAC):** Supports user registration and login, workspace sharing across collaborators, and granular **Owner**, **Contributor**, and **Viewer** permissions.
- 📋 **Audit Logging:** Tracks key workspace, document, and access events for accountability.
- 🎨 **Clean Workspace UI:** Light-mode `100vh` interface built with **Bootstrap 5** and vanilla JavaScript featuring a retractable sidebar, document management modal, optimistic chat message rendering, and safe Markdown rendering via **Marked** and **DOMPurify**.

---

## 🛠️ Tech Stack

- ⚙️ **Backend:** C#, ASP.NET Core MVC (.NET 10), Entity Framework Core (Code-First)
- 🧠 **AI & Orchestration:** Microsoft Semantic Kernel, Google Gemini (`gemini-embedding-001` & Gemini chat models via `v1beta` API)
- 📑 **Document Parsing:** UglyToad.PdfPig
- 🗄️ **Database:** Microsoft SQL Server (`RagWorkspaceDb`)
- 🖥️ **Frontend:** Razor Views, Bootstrap 5, JavaScript, Marked, DOMPurify

---

## 📦 Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (`10.0.x` or later)
- [SQL Server](https://www.microsoft.com/sql-server) (LocalDB, Express, or Developer Edition)
- A [Google AI Studio / Gemini API Key](https://aistudio.google.com/)

---

## 🚀 Getting Started

### 1️⃣ Clone the Repository

```bash
git clone [https://github.com/KatXPanda/RagWorkspace.git](https://github.com/KatXPanda/RagWorkspace.git)
cd RagWorkspace
