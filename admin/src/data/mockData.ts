export type UserRole = 'super_admin' | 'faculty';
export type NavSection =
  | 'sessions'
  | 'alerts'
  | 'faculty'
  | 'roster'
  | 'audit'
  | 'settings';

export type SessionStatus = 'ACTIVE' | 'RESTRICTED' | 'OFFLINE' | 'EXITED';

export interface AuthAccount {
  role: UserRole;
  name: string;
  email: string;
  initials: string;
  department?: string;
}

export interface FacultyRecord {
  email: string;
  name: string;
  department: string;
  enabled: boolean;
  addedAt: string;
}

export interface StudentSessionRecord {
  sessionId: string;
  studentName: string;
  studentEmail: string;
  machineName: string;
  windowsUser: string;
  assignedFacultyEmail: string;
  assignedFacultyName: string;
  status: SessionStatus;
  examTitle: string;
  wifiSignal: number;
  networkState: 'ONLINE' | 'CAPTIVE_PORTAL' | 'OFFLINE';
  totpSecret: string;
  startedAtMs: number;
  signedInLabel: string;
  duplicateMachine?: string;
  isFrozen?: boolean;
}

export interface SecurityIncidentRecord {
  incidentId: string;
  sessionId: string;
  studentName: string;
  studentEmail: string;
  machineName: string;
  windowsUser: string;
  assignedFacultyEmail: string;
  category: 'ScreenSharing' | 'RemoteControlSoftware' | 'WindowsRemoteDesktop';
  processName: string;
  details: string;
  reviewStatus: 'PENDING_REVIEW' | 'APPROVED_RECHECK' | 'RESOLVED';
  capturedAtLabel: string;
  snapshotWidth: number;
  snapshotHeight: number;
  snapshotSizeKb: number;
}

export interface AuditLogEntry {
  id: string;
  timestampLabel: string;
  actorName: string;
  actorEmail: string;
  actorRole: UserRole;
  action: 'REMOTE_EXIT' | 'TOTP_PIN_EXIT' | 'FACULTY_TOGGLED' | 'STUDENT_ASSIGNED' | 'RECHECK_AUTHORIZED' | 'SCREEN_FROZEN';
  target: string;
  details: string;
}

export const DEMO_ACCOUNTS: AuthAccount[] = [
  {
    role: 'super_admin',
    name: 'Dr. Venkata Sai',
    email: 'superadmin@klu.edu',
    initials: 'VS',
    department: 'Examination Cell',
  },
  {
    role: 'faculty',
    name: 'Prof. Priya Sharma',
    email: 'faculty1@klu.edu',
    initials: 'PS',
    department: 'CSE Lab A',
  },
  {
    role: 'faculty',
    name: 'Prof. Arjun Nair',
    email: 'faculty2@klu.edu',
    initials: 'AN',
    department: 'CSE Lab B',
  },
];

export const INITIAL_FACULTIES: FacultyRecord[] = [
  {
    email: 'faculty1@klu.edu',
    name: 'Prof. Priya Sharma',
    department: 'CSE Lab A (Block C-201)',
    enabled: true,
    addedAt: 'Dec 12, 2026',
  },
  {
    email: 'faculty2@klu.edu',
    name: 'Prof. Arjun Nair',
    department: 'CSE Lab B (Block C-204)',
    enabled: true,
    addedAt: 'Dec 12, 2026',
  },
  {
    email: 'faculty3@klu.edu',
    name: 'Prof. Kavitha Rao',
    department: 'IT Lab 1 (Block A-105)',
    enabled: false,
    addedAt: 'Dec 13, 2026',
  },
];

const NOW = Date.now();
const MIN = 60_000;

export const INITIAL_SESSIONS: StudentSessionRecord[] = [
  {
    sessionId: 'ses-101',
    studentName: 'Aarav Reddy',
    studentEmail: 'aarav.2300031@klu.edu',
    machineName: 'LABC201-PC04',
    windowsUser: 'exam_pc04',
    assignedFacultyEmail: 'faculty1@klu.edu',
    assignedFacultyName: 'Prof. Priya Sharma',
    status: 'RESTRICTED',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 92,
    networkState: 'ONLINE',
    totpSecret: 'JBSWY3DPEHPK3PXP',
    startedAtMs: NOW - 84 * MIN,
    signedInLabel: '12:51 PM',
  },
  {
    sessionId: 'ses-102',
    studentName: 'Diya Menon',
    studentEmail: 'diya.2300042@klu.edu',
    machineName: 'LABC201-PC07',
    windowsUser: 'exam_pc07',
    assignedFacultyEmail: 'faculty1@klu.edu',
    assignedFacultyName: 'Prof. Priya Sharma',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 88,
    networkState: 'ONLINE',
    totpSecret: 'KRSXG5BAI5QXIZLS',
    startedAtMs: NOW - 91 * MIN,
    signedInLabel: '12:44 PM',
  },
  {
    sessionId: 'ses-103',
    studentName: 'Rohan Kulkarni',
    studentEmail: 'rohan.2300019@klu.edu',
    machineName: 'LABC201-PC11',
    windowsUser: 'exam_pc11',
    assignedFacultyEmail: 'faculty1@klu.edu',
    assignedFacultyName: 'Prof. Priya Sharma',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 79,
    networkState: 'ONLINE',
    totpSecret: 'MFRGGZDFMZTWQ2LK',
    startedAtMs: NOW - 76 * MIN,
    signedInLabel: '12:59 PM',
    duplicateMachine: 'LABC204-PC18',
  },
  {
    sessionId: 'ses-104',
    studentName: 'Sneha Iyer',
    studentEmail: 'sneha.2300088@klu.edu',
    machineName: 'LABC201-PC12',
    windowsUser: 'exam_pc12',
    assignedFacultyEmail: 'faculty1@klu.edu',
    assignedFacultyName: 'Prof. Priya Sharma',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 94,
    networkState: 'ONLINE',
    totpSecret: 'NBSWY3DPFQQHO33S',
    startedAtMs: NOW - 88 * MIN,
    signedInLabel: '12:47 PM',
  },
  {
    sessionId: 'ses-105',
    studentName: 'Karthik Varma',
    studentEmail: 'karthik.2300105@klu.edu',
    machineName: 'LABC201-PC15',
    windowsUser: 'exam_pc15',
    assignedFacultyEmail: 'faculty1@klu.edu',
    assignedFacultyName: 'Prof. Priya Sharma',
    status: 'OFFLINE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 24,
    networkState: 'CAPTIVE_PORTAL',
    totpSecret: 'ONSWG4TFOQQHO33S',
    startedAtMs: NOW - 65 * MIN,
    signedInLabel: '01:10 PM',
  },
  {
    sessionId: 'ses-106',
    studentName: 'Meera Krishnan',
    studentEmail: 'meera.2300112@klu.edu',
    machineName: 'LABC204-PC02',
    windowsUser: 'exam_b02',
    assignedFacultyEmail: 'faculty2@klu.edu',
    assignedFacultyName: 'Prof. Arjun Nair',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 96,
    networkState: 'ONLINE',
    totpSecret: 'GEZDGNBVGY3TQOJQ',
    startedAtMs: NOW - 95 * MIN,
    signedInLabel: '12:40 PM',
  },
  {
    sessionId: 'ses-107',
    studentName: 'Siddharth Joshi',
    studentEmail: 'siddharth.2300144@klu.edu',
    machineName: 'LABC204-PC05',
    windowsUser: 'exam_b05',
    assignedFacultyEmail: 'faculty2@klu.edu',
    assignedFacultyName: 'Prof. Arjun Nair',
    status: 'RESTRICTED',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 85,
    networkState: 'ONLINE',
    totpSecret: 'MZXW6YTBOI======',
    startedAtMs: NOW - 52 * MIN,
    signedInLabel: '01:23 PM',
  },
  {
    sessionId: 'ses-108',
    studentName: 'Ananya Deshmukh',
    studentEmail: 'ananya.2300161@klu.edu',
    machineName: 'LABC204-PC09',
    windowsUser: 'exam_b09',
    assignedFacultyEmail: 'faculty2@klu.edu',
    assignedFacultyName: 'Prof. Arjun Nair',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 91,
    networkState: 'ONLINE',
    totpSecret: 'ORSXG5A========= ',
    startedAtMs: NOW - 82 * MIN,
    signedInLabel: '12:53 PM',
  },
  {
    sessionId: 'ses-109',
    studentName: 'Vikram Aditya',
    studentEmail: 'vikram.2300178@klu.edu',
    machineName: 'LABC204-PC14',
    windowsUser: 'exam_b14',
    assignedFacultyEmail: 'faculty2@klu.edu',
    assignedFacultyName: 'Prof. Arjun Nair',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 83,
    networkState: 'ONLINE',
    totpSecret: 'N5XW6ZDPNZQXI2LM',
    startedAtMs: NOW - 79 * MIN,
    signedInLabel: '12:56 PM',
  },
  {
    sessionId: 'ses-110',
    studentName: 'Neha Choudhary',
    studentEmail: 'neha.2300201@klu.edu',
    machineName: 'LABC204-PC19',
    windowsUser: 'exam_b19',
    assignedFacultyEmail: 'faculty2@klu.edu',
    assignedFacultyName: 'Prof. Arjun Nair',
    status: 'EXITED',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 90,
    networkState: 'ONLINE',
    totpSecret: 'PFSWY3DPEHPK3PXP',
    startedAtMs: NOW - 110 * MIN,
    signedInLabel: '12:25 PM',
  },
  {
    sessionId: 'ses-111',
    studentName: 'Tanvi Bansal',
    studentEmail: 'tanvi.2300999@klu.edu',
    machineName: 'LAPTOP-88X2K',
    windowsUser: 'tanvi_b',
    assignedFacultyEmail: 'UNASSIGNED',
    assignedFacultyName: 'Unassigned',
    status: 'ACTIVE',
    examTitle: 'CS301 Mid-Term Coding',
    wifiSignal: 67,
    networkState: 'ONLINE',
    totpSecret: 'QRSXG5BAI5QXIZLS',
    startedAtMs: NOW - 19 * MIN,
    signedInLabel: '01:56 PM',
  },
];

export const INITIAL_INCIDENTS: SecurityIncidentRecord[] = [
  {
    incidentId: 'INC-8941',
    sessionId: 'ses-101',
    studentName: 'Aarav Reddy',
    studentEmail: 'aarav.2300031@klu.edu',
    machineName: 'LABC201-PC04',
    windowsUser: 'exam_pc04',
    assignedFacultyEmail: 'faculty1@klu.edu',
    category: 'ScreenSharing',
    processName: 'remoting_desktop.exe',
    details: 'Detected active Chrome Remote Desktop indicator banner: "Your desktop is currently shared with helper@gmail.com".',
    reviewStatus: 'PENDING_REVIEW',
    capturedAtLabel: '02:09 PM',
    snapshotWidth: 960,
    snapshotHeight: 540,
    snapshotSizeKb: 84,
  },
  {
    incidentId: 'INC-8942',
    sessionId: 'ses-107',
    studentName: 'Siddharth Joshi',
    studentEmail: 'siddharth.2300144@klu.edu',
    machineName: 'LABC204-PC05',
    windowsUser: 'exam_b05',
    assignedFacultyEmail: 'faculty2@klu.edu',
    category: 'RemoteControlSoftware',
    processName: 'AnyDesk.exe',
    details: 'Active remote control application running in user session: anydesk (Session 1). Exam DOM concealed immediately.',
    reviewStatus: 'PENDING_REVIEW',
    capturedAtLabel: '02:11 PM',
    snapshotWidth: 960,
    snapshotHeight: 540,
    snapshotSizeKb: 92,
  },
];

export const INITIAL_AUDIT_LOGS: AuditLogEntry[] = [
  {
    id: 'LOG-104',
    timestampLabel: '02:11 PM',
    actorName: 'Klyro Watchdog',
    actorEmail: 'system@klyro.local',
    actorRole: 'super_admin',
    action: 'SCREEN_FROZEN',
    target: 'Siddharth Joshi (LABC204-PC05)',
    details: 'Auto-concealed ExamWebView and uploaded 92 KB JPEG evidence INC-8942 to Firestore.',
  },
  {
    id: 'LOG-103',
    timestampLabel: '02:04 PM',
    actorName: 'Prof. Arjun Nair',
    actorEmail: 'faculty2@klu.edu',
    actorRole: 'faculty',
    action: 'REMOTE_EXIT',
    target: 'Neha Choudhary (LABC204-PC19)',
    details: 'Triggered instant remote exit via RTDB SSE after paper submission.',
  },
  {
    id: 'LOG-102',
    timestampLabel: '01:45 PM',
    actorName: 'Dr. Venkata Sai',
    actorEmail: 'superadmin@klu.edu',
    actorRole: 'super_admin',
    action: 'FACULTY_TOGGLED',
    target: 'Prof. Kavitha Rao (faculty3@klu.edu)',
    details: 'Disabled faculty access permissions prior to Block A shift rotation.',
  },
  {
    id: 'LOG-101',
    timestampLabel: '12:30 PM',
    actorName: 'Dr. Venkata Sai',
    actorEmail: 'superadmin@klu.edu',
    actorRole: 'super_admin',
    action: 'STUDENT_ASSIGNED',
    target: 'CS301 Batch A & B (20 Students)',
    details: 'Imported CSV roster mapping 10 students to faculty1@klu.edu and 10 to faculty2@klu.edu.',
  },
];
