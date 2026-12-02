# QualiTrack Backend

Backend API untuk sistem **QualiTrack** — aplikasi manajemen audit internal, temuan (finding), dan tindakan perbaikan (CAPA) berbasis standar ISO 9001 & ISO 14001.

---

## Tech Stack

- **Framework**: ASP.NET Core 10
- **ORM**: Entity Framework Core 10
- **Database**: PostgreSQL 16
- **Auth**: JWT Bearer Token
- **Email**: MailKit (Gmail SMTP)
- **PDF**: QuestPDF
- **Storage**: Local filesystem (Docker volume)
- **Deployment**: Docker + Docker Compose

---

## Cara Menjalankan

### Lokal (tanpa Docker)

```bash
# Clone repo
git clone https://github.com/pens-pbl/QualiTrack-backend.git
cd QualiTrack-backend

# Sesuaikan connection string di appsettings.json
# Jalankan migration
dotnet ef database update

# Jalankan server
dotnet run
```

### Lokal (dengan Docker)

```bash
# Buat file .env
echo "JWT_SECRET=your-secret-key-minimal-32-chars" > .env

# Build dan jalankan
docker compose up -d --build

# Cek status
docker compose ps
```

### Server Production

```bash
ssh d4@10.154.0.116
cd ~/apps/QualiTrack-backend
git pull origin main
docker compose down
docker compose up -d --build
```

## Environment Variables

| Variable | Keterangan |
|---|---|
| `ConnectionStrings__Supabase` | Connection string PostgreSQL |
| `Jwt__Key` | Secret key JWT (min 32 karakter) |
| `Jwt__Issuer` | Issuer JWT |
| `Jwt__Audience` | Audience JWT |
| `Storage__UseS3` | `true` untuk S3, `false` untuk local storage |

---

## API Endpoints

Endpoint daftar yang mendukung pagination menerima `pageNumber` (mulai dari 1) dan
`pageSize` (1 sampai 100). Pagination hanya aktif jika salah satu parameter
dikirim. Tanpa parameter, jumlah data dan bentuk JSON tetap seperti sebelumnya.
Endpoint `profile/recent-activity` tetap memakai batas bawaan `limit=10`
ketika pagination tidak diminta.
Saat pagination aktif, field `total` pada respons berbentuk `{ total, data }`
berisi jumlah seluruh data yang cocok dengan filter, sementara `data` berisi
halaman yang diminta. Endpoint yang semula mengembalikan array tetap
mengembalikan array; ketika pagination diminta, jumlah total dan informasi
halaman tersedia di header `X-Total-Count`, `X-Total-Pages`,
`X-Current-Page`, dan `X-Page-Size`.

Jika `dotnet run` gagal dengan PostgreSQL `28P01`, cocokkan kredensial di `.env`
atau `ConnectionStrings__Supabase` dengan akun pada database yang sedang
berjalan. PostgreSQL dalam Docker memakai volume persisten; mengganti
`POSTGRES_PASSWORD` di Compose saja tidak mengganti sandi akun yang sudah ada.

Untuk menjalankan API di host sambil memakai PostgreSQL Compose, buka port
database hanya di localhost dengan override lokal:

```bash
docker compose -f docker-compose.yml -f docker-compose.local.yml up -d db
```

Jalankan `dotnet run`. Port `5434` diatur hanya untuk profil lokal di
`Properties/launchSettings.json`; `.env` dan konfigurasi Docker di VPS tidak
perlu diubah. Perintah Compose tersebut dapat me-recreate container database
yang sedang berjalan; pastikan waktu restart sesuai sebelum menjalankannya.
`POSTGRES_HOST` juga tersedia jika database host berbeda dari `localhost`.

Base URL: `https://be.qualitrack.labs.it.pens.ac.id`

Auth header: `Authorization: Bearer {token}`

### 🔐 Auth — `/api/Auth`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| POST | `/register` | Register user baru + kirim OTP | ❌ |
| POST | `/verify-email` | Verifikasi OTP email | ❌ |
| POST | `/resend-otp` | Kirim ulang OTP | ❌ |
| POST | `/login` | Login → dapat JWT token | ❌ |
| POST | `/logout` | Logout | ✅ |
| GET | `/whoami` | Info user yang sedang login | ✅ |
| GET | `/profile` | Detail profil user | ✅ |
| GET | `/auditors` | List user dengan role Auditor | ✅ |
| GET | `/users` | List semua user | ✅ |
| GET | `/pic-candidates` | List kandidat PIC untuk CAPA | ✅ |
| PUT | `/update-profile` | Update nama lengkap | ✅ |
| POST | `/change-password` | Ganti password | ✅ |
| POST | `/upload-profile-photo` | Upload foto profil | ✅ |
| POST | `/request-email-change-otp` | Request OTP untuk ganti email | ✅ |
| POST | `/verify-email-change` | Verifikasi OTP → update email | ✅ |
| POST | `/forgot-password/request-otp` | Request OTP lupa password | ❌ |
| POST | `/forgot-password/verify-otp` | Verifikasi OTP → dapat reset token | ❌ |
| POST | `/forgot-password/reset` | Reset password | ❌ |

### 📋 Audit Plan — `/api/AuditPlan`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | List semua audit plan | ✅ |
| GET | `/{id}` | Detail audit plan | ✅ |
| POST | `/` | Buat audit plan baru | ✅ Admin/QM |
| PUT | `/{id}` | Update audit plan | ✅ Admin/QM |
| DELETE | `/{id}` | Hapus audit plan | ✅ Admin/QM |

### 🗓️ Audit Session — `/api/AuditSession`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| POST | `/` | Mulai sesi audit | ✅ |
| GET | `/{id}` | Detail sesi audit | ✅ |
| GET | `/by-schedule/{scheduleId}` | Sesi berdasarkan schedule | ✅ |
| POST | `/{sessionId}/summary` | Tambah/update summary sesi | ✅ |
| GET | `/{sessionId}/summary` | Ambil summary sesi | ✅ |

### ✅ Audit Response — `/api/AuditResponse`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| POST | `/batch` | Submit jawaban checklist sekaligus | ✅ |
| POST | `/progress` | Simpan progress checklist | ✅ |
| GET | `/by-session/{sessionId}` | Jawaban berdasarkan sesi | ✅ |

### 📝 Finding — `/api/findings`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | List finding + filter | ✅ |
| GET | `/{id}` | Detail finding | ✅ |
| GET | `/without-capa` | Finding yang belum ada CAPA | ✅ |
| GET | `/by-session/{sessionId}` | Finding berdasarkan sesi | ✅ |
| POST | `/` | Catat finding baru | ✅ |
| PUT | `/{id}` | Update finding | ✅ |
| DELETE | `/{id}` | Hapus finding | ✅ |

**Query Parameters untuk `GET /api/findings`:**

| Parameter | Tipe | Keterangan |
|---|---|---|
| `status` | string | `Open`, `InProgress`, `Closed`. Alias yang diterima: `open`, `inprogress`, `in_progress`, `In Progress`, `in-progress`, `closed` |
| `categoryName` | string | Nama kategori, contoh `Minor NC` |
| `from` | ISO datetime | `FoundAt >= from` |
| `to` | ISO datetime | `FoundAt <= to` |

- Hasil diurutkan `FoundAt` terbaru lebih dulu.
- Nilai `status` tidak valid → `400 { "message": "Status tidak valid. Gunakan Open, InProgress, atau Closed." }`.
- Contoh: `GET /api/findings?status=In%20Progress&categoryName=Minor%20NC`.

### 🔧 CAPA — `/api/Capa`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | List semua CAPA | ✅ |
| GET | `/{id}` | Detail CAPA | ✅ |
| GET | `/overdue` | CAPA yang melewati deadline | ✅ |
| POST | `/finding/{findingId}` | Buat CAPA dari finding | ✅ |
| PUT | `/{id}` | Update CAPA | ✅ |
| POST | `/{id}/actions` | Tambah action CAPA | ✅ |
| POST | `/{id}/closeout` | Close out CAPA | ✅ |
| DELETE | `/{id}` | Hapus CAPA | ✅ |

### 📁 Upload Evidence — `/api/Upload`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| POST | `/finding/{findingId}` | Upload evidence finding | ✅ |
| POST | `/capa-action/{actionId}` | Upload evidence CAPA action | ✅ |
| GET | `/finding/{findingId}` | List file evidence finding | ✅ |
| DELETE | `/{fileId}` | Hapus file evidence | ✅ |

### 📋 Checklist — `/api/Checklist`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | List semua checklist template | ✅ |
| GET | `/{id}` | Detail checklist | ✅ |
| GET | `/{id}/items` | Item-item checklist | ✅ |
| POST | `/` | Buat checklist baru | ✅ |
| DELETE | `/{id}` | Hapus checklist | ✅ |

### 📊 Dashboard — `/api/Dashboard`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/summary` | Summary cards dashboard | ✅ |
| GET | `/compliance-score` | Compliance score per department | ✅ |
| GET | `/audit-schedule` | Jadwal audit bulanan | ✅ |
| GET | `/monthly-report` | Laporan bulanan | ✅ |

### 📈 Quality Scores — `/api/quality-scores`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/trend?year=2026` | Quality trend per bulan (yearly) | ✅ |
| GET | `/department-trend?timeframe=all` | Compliance trend per department dengan perbandingan month-over-month | ✅ |
| GET | `/overall-trend?timeframe=all` | Overall compliance trend | ✅ |

**Query Parameters untuk `/department-trend`:**
- `timeframe`: `all`, `3m`, `6m`, `1y` (default: `all`)

**Response `/department-trend` includes:**
- `previousScore`: Score bulan sebelumnya
- `difference`: Selisih dengan bulan lalu
- `trend`: Indicator `"up"`, `"down"`, atau `"stable"`

```

### 📄 Audit Report — `/api/AuditReport`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | List audit yang sudah completed | ✅ |
| GET | `/{sessionId}` | Detail laporan audit | ✅ |

### 📄 PDF — `/api/Pdf`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/audit-report/{sessionId}` | Generate & download PDF laporan audit | ✅ |

### ⚙️ System Configuration — `/api/system-config`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/timezone` | Get timezone config | ✅ Admin |
| PUT | `/timezone` | Update timezone | ✅ Admin |
| GET | `/date-format` | Get date format config | ✅ Admin |
| PUT | `/date-format` | Update date format | ✅ Admin |
| GET | `/finding-categories` | List finding categories | ✅ Admin |
| POST | `/finding-categories` | Create finding category | ✅ Admin |
| PUT | `/finding-categories/{id}` | Update finding category | ✅ Admin |
| DELETE | `/finding-categories/{id}` | Delete finding category | ✅ Admin |
| GET | `/capa-statuses` | List CAPA statuses | ✅ Admin |
| POST | `/capa-statuses` | Create CAPA status | ✅ Admin |
| PUT | `/capa-statuses/{id}` | Update CAPA status | ✅ Admin |
| DELETE | `/capa-statuses/{id}` | Delete CAPA status | ✅ Admin |

### 🏢 Department Management — `/api/departments`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | List all departments | ✅ Admin |
| GET | `/{id}` | Get department by ID | ✅ Admin |
| POST | `/` | Create department | ✅ Admin |
| PUT | `/{id}` | Update department | ✅ Admin |
| PATCH | `/{id}/status` | Toggle active/inactive | ✅ Admin |
| DELETE | `/{id}` | Delete department | ✅ Admin |

### ❤️ Health Check — `/api/Health`

| Method | Endpoint | Deskripsi | Auth |
|---|---|---|---|
| GET | `/` | Cek status server | ❌ |

---

## Format Tanggal pada Response

Semua response yang membawa tanggal mengirim **dua representasi**:

| Representasi | Contoh | Kegunaan |
|---|---|---|
| ISO 8601 (field lama) | `"2026-08-21T02:15:00Z"` | Sorting, filtering, parsing, perhitungan waktu |
| Human readable (`*Formatted`) | `"21 August 2026"` / `"21 August 2026, 14:30"` | Langsung ditampilkan di UI |

- Format: `dd MMMM yyyy` (tanggal) dan `dd MMMM yyyy, HH:mm` (timestamp), bahasa Inggris, zona **WIB (Asia/Jakarta)**.
- Field `*Formatted` bersifat **additive/non-breaking**; field ISO lama tidak diubah.
- Detail daftar field per endpoint ada di [`docs/CHANGELOG.md`](../docs/CHANGELOG.md).

---

## Auth Flow

```
Register → OTP dikirim ke email → verify-email → bisa login

Lupa password:
forgot-password/request-otp → forgot-password/verify-otp → forgot-password/reset

Ganti email:
request-email-change-otp → verify-email-change
```

---

## Role

| Role | Keterangan |
|---|---|
| `Admin` | Akses penuh |
| `QualityManager` | Kelola audit plan, lihat semua data |
| `AuditorInternal` | Auditor internal |
| `Auditee` | Pihak yang diaudit |

---

## Struktur Project

```
QualiTrack/
├── Controllers/       # API endpoints
├── Models/            # Entity models
├── DTOs/              # Data Transfer Objects
├── Data/              # DbContext + seeder
├── Services/          # Email, PDF, storage services
├── Migrations/        # EF Core migrations
├── Middlewares/       # Global exception handler
├── Filters/           # Validation filters
├── Repositories/      # Repository pattern
├── Dockerfile
├── docker-compose.yml
└── docker-compose.dev.yml
```

---

