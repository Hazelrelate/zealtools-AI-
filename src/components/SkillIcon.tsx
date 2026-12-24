import React from "react";
import {
  BookOpen,
  Code2,
  Edit3,
  FileText,
  GraduationCap,
  Languages,
  Lightbulb,
  ListTree,
  Maximize2,
  MessageSquare,
  Scale,
  Search,
  Sparkles,
  Terminal,
  Wand2,
} from "lucide-react";

const ICON_MAP: Record<string, React.ComponentType<{ className?: string }>> = {
  Sparkles,
  Languages,
  BookOpen,
  ListTree,
  Wand2,
  Maximize2,
  Scale,
  MessageSquare,
  Code2,
  GraduationCap,
  FileText,
  Lightbulb,
  Search,
  Terminal,
  Edit3,
};

interface SkillIconProps {
  name: string;
  className?: string;
}

export const SkillIcon: React.FC<SkillIconProps> = ({ name, className = "w-4 h-4" }) => {
  const Icon = ICON_MAP[name] ?? Sparkles;
  return <Icon className={className} />;
};
